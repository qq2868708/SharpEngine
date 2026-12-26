using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.Interop;

namespace SharpEngine.UI;

public enum UiPointerEventKind : uint
{
    Move = 0,
    Down = 1,
    Up = 2,
    Cancel = 3,
    Wheel = 4,
    Leave = 5,
}

public enum UiKeyEventKind : uint
{
    Down = 0,
    Up = 1,
    TextInput = 2,
}

public sealed class UiHost
{
    private readonly Dictionary<string, (int TextureId, int Width, int Height)> TextureCache = new(StringComparer.Ordinal);
    private readonly UiCanvasDrawList DrawList = new();
    private readonly List<UiWidget> FlatElements = new();
    private readonly HashSet<UiEmbeddedHostWidget> MountedEmbeddedHosts = new();
    private readonly HashSet<UiWidget> BehaviorHoveredWidgets = new();
    private readonly List<UiWidget> ActivePointerBehaviorWidgets = new();

    private UiWidget? RootValue;
    private UiWidget? ActivePopupValue;
    private UiWidget? DelegatedPopup;
    private UiRect ActivePopupAnchor;
    private UiWidget? HoveredWidget;
    private UiWidget? PressedWidget;
    private UiWidget? CapturedWidget;
    private UiWidget? FocusedWidget;
    private UiWidget? DragCandidateWidget;
    private UiBehaviorBase? DragCandidateBehavior;
    private float DragStartX;
    private float DragStartY;
    private float DragCursorX;
    private float DragCursorY;
    private UiDragPayload? ActiveDragPayload;
    private UiDragPayload? ExternalDragPayload;
    private UiWidget? ActiveDragSourceWidget;
    private UiBehaviorBase? ActiveDragSourceBehavior;
    private UiWidget? CurrentDropTargetWidget;
    private UiBehaviorBase? CurrentDropTargetBehavior;
    private bool CurrentDropTargetCanAccept;
    private UiWidget? LastClickedButton;
    private string LastClickedButtonId = string.Empty;
    private string LastClickedButtonAction = string.Empty;
    private long LastClickedButtonTimestamp;
    private float LastClickedButtonX;
    private float LastClickedButtonY;
    private UiThemeTokens ThemeValue = UiThemeTokens.DefaultDark;
    private bool LayoutDirty = true;
    private bool PaintDirty = true;
    private bool SubmittedOnce;
    private float LastWidth = -1.0f;
    private float LastHeight = -1.0f;
    private UiSize? ReferenceSizeValue;
    private float CurrentScale = 1.0f;
    private string LastPublishedSnapshot = string.Empty;

    internal Func<string, (int TextureId, int Width, int Height)> TextureResolver
    {
        get;
    }

    private string HostIdValue;

    public UiHost(string HostId, string SlotId)
    {
        HostIdValue = HostId;
        this.SlotId = SlotId;
        TextureResolver = ResolveTexture;
    }

    public string HostId
    {
        get
        {
            return HostIdValue;
        }
        internal set
        {
            if (string.Equals(HostIdValue, value, StringComparison.Ordinal))
            {
                return;
            }
            ClearNativeSubmission();
            HostIdValue = value;
            SubmittedOnce = false;
            LastPublishedSnapshot = string.Empty;
            LayoutDirty = true;
            PaintDirty = true;
        }
    }

    public bool EmbeddedOnly
    {
        get;
        set;
    }

    internal UiHost? EmbeddingParent
    {
        get;
        set;
    }

    internal UiRect EmbeddedBoundsInParent
    {
        get;
        set;
    }

    internal bool IsClosingPopupOnPointerDown
    {
        get;
        private set;
    }

    internal float LastPopupDismissPointerX
    {
        get;
        private set;
    }

    internal float LastPopupDismissPointerY
    {
        get;
        private set;
    }

    public void ClearNativeSubmission()
    {
        if (!EmbeddedOnly && EmbeddingParent is null)
        {
            unsafe
            {
                NativeUiBridge.SubmitCanvas(HostIdValue, SlotId, null);
            }
            NativeUiBridge.PublishSnapshot(HostIdValue, SlotId, "[]");
        }
        SubmittedOnce = false;
        LastPublishedSnapshot = string.Empty;
        PaintDirty = true;
    }
    public string SlotId
    {
        get;
    }

    internal float ViewportWidth
    {
        get
        {
            return LastWidth;
        }
    }

    internal float ViewportHeight
    {
        get
        {
            return LastHeight;
        }
    }
    public Func<string, string?>? TexturePathResolver
    {
        get;
        set;
    }
    public event Action<string>? ActionTriggered;
    public event Action<UiThemeTokens>? ThemeChanged;

    public UiThemeTokens Theme
    {
        get
        {
            return ThemeValue;
        }
        set
        {
            SetTheme(value ?? UiThemeTokens.DefaultDark);
        }
    }

    public void SetTheme(UiThemeTokens NewTheme)
    {
        ThemeValue = NewTheme ?? UiThemeTokens.DefaultDark;
        RootValue?.ReapplyThemeRecursive(ThemeValue);
        ActivePopupValue?.ReapplyThemeRecursive(ThemeValue);
        ThemeChanged?.Invoke(ThemeValue);
        MarkLayoutDirty();
    }

    public UiSize? ReferenceSize
    {
        get
        {
            return ReferenceSizeValue;
        }
        set
        {
            if (ReferenceSizeValue != value)
            {
                ReferenceSizeValue = value;
                MarkLayoutDirty();
            }
        }
    }

    public float EffectiveScale
    {
        get
        {
            return CurrentScale;
        }
    }

    public float ComputeScale(float Width, float Height)
    {
        if (ReferenceSizeValue is { Width: > 1.0f, Height: > 1.0f } Ref && Width > 0.0f && Height > 0.0f)
        {
            return Math.Clamp(MathF.Min(Width / Ref.Width, Height / Ref.Height), 0.05f, 16.0f);
        }
        return 1.0f;
    }

    public UiWidget? Root
    {
        get
        {
            return RootValue;
        }
        set
        {
            if (ReferenceEquals(RootValue, value))
            {
                return;
            }
            if (RootValue is not null)
            {
                DetachAllMountedEmbeddedHosts();
                RootValue.AttachHostRecursive(null);
            }
            RootValue = value;
            HoveredWidget = null;
            PressedWidget = null;
            CapturedWidget = null;
            FocusedWidget = null;
            BehaviorHoveredWidgets.Clear();
            ActivePointerBehaviorWidgets.Clear();
            ClosePopup();
            CancelActiveDrag();
            ClearExternalDragState();
            ClearButtonClickRecord();
            if (RootValue is not null)
            {
                RootValue.AttachHostRecursive(this);
            }
            MarkLayoutDirty();
        }
    }

    public UiWidget? ActivePopup
    {
        get
        {
            if (ActivePopupValue is not null)
            {
                return ActivePopupValue;
            }
            if (DelegatedPopup is not null && EmbeddingParent is not null &&
                ReferenceEquals(EmbeddingParent.ActivePopup, DelegatedPopup))
            {
                return DelegatedPopup;
            }
            return null;
        }
    }

    public int LastDrawCommandCount
    {
        get;
        private set;
    }

    public int LastVertexCount
    {
        get;
        private set;
    }

    public int LastIndexCount
    {
        get;
        private set;
    }

    public IReadOnlyList<string> LastViewportSlots
    {
        get
        {
            return DrawList.EmittedViewportSlots;
        }
    }

    public bool LastFrameHasVertexColor(UiColor Color, int Tolerance = 0)
    {
        return DrawList.HasVertexColor(Color, Tolerance);
    }

    public bool TryGetLastViewportSlotBounds(string SlotKind, out UiRect Bounds)
    {
        return DrawList.TryGetViewportSlotBounds(SlotKind, out Bounds);
    }

    public UiWidget? Focused
    {
        get
        {
            return FocusedWidget;
        }
    }

    internal UiDragPayload? ActiveDragPayloadState
    {
        get
        {
            return ActiveDragPayload;
        }
    }

    internal bool HasActivePointerCaptureOrDrag
    {
        get
        {
            return CapturedWidget is not null ||
                DragCandidateWidget is not null ||
                DragCandidateBehavior is not null ||
                ActiveDragPayload is not null;
        }
    }

    internal bool IsWidgetCaptured(UiWidget Widget)
    {
        return ReferenceEquals(CapturedWidget, Widget);
    }

    internal void MarkLayoutDirty()
    {
        LayoutDirty = true;
        PaintDirty = true;
        EmbeddingParent?.MarkLayoutDirty();
    }

    internal void MarkPaintDirty()
    {
        PaintDirty = true;
        EmbeddingParent?.MarkPaintDirty();
    }

    internal void AttachEmbeddingParent(UiHost ParentHost)
    {
        if (EmbeddingParent is null && (SubmittedOnce || !string.IsNullOrEmpty(LastPublishedSnapshot)))
        {
            ClearNativeSubmission();
        }
        EmbeddingParent = ParentHost;
        if (!string.IsNullOrEmpty(ParentHost.HostId) &&
            !string.Equals(HostIdValue, ParentHost.HostId, StringComparison.Ordinal))
        {
            HostId = ParentHost.HostId;
        }
    }

    internal void DetachEmbeddingParent(UiHost PreviousParent)
    {
        if (!ReferenceEquals(EmbeddingParent, PreviousParent))
        {
            return;
        }
        if (DelegatedPopup is not null)
        {
            var ClosingDelegated = DelegatedPopup;
            DelegatedPopup = null;
            if (ReferenceEquals(PreviousParent.ActivePopup, ClosingDelegated))
            {
                PreviousParent.ClosePopup();
            }
        }
        EmbeddingParent = null;
    }

    internal void EnsureEmbeddedLayout(float Width, float Height)
    {
        if (Width <= 0.0f || Height <= 0.0f)
        {
            return;
        }
        var NextScale = ComputeScale(Width, Height);
        if (!SubmittedOnce || LayoutDirty ||
            MathF.Abs(LastWidth - Width) > 0.25f || MathF.Abs(LastHeight - Height) > 0.25f ||
            MathF.Abs(CurrentScale - NextScale) > 0.0005f)
        {
            LastWidth = Width;
            LastHeight = Height;
            CurrentScale = NextScale;
            PerformLayout(Width / CurrentScale, Height / CurrentScale);
            LayoutDirty = false;
            PaintDirty = true;
            SubmittedOnce = true;
        }
    }

    internal void PaintEmbedded(UiCanvasDrawList TargetDrawList)
    {
        if (LastWidth <= 0.0f || LastHeight <= 0.0f)
        {
            return;
        }
        if (LayoutDirty)
        {
            EnsureEmbeddedLayout(LastWidth, LastHeight);
        }
        var Scale = MathF.Max(0.01f, CurrentScale);
        var LogicalRect = new UiRect(0.0f, 0.0f, LastWidth / Scale, LastHeight / Scale);
        var UseScale = MathF.Abs(Scale - 1.0f) > 0.001f;
        if (UseScale)
        {
            TargetDrawList.PushTransform(0.0f, 0.0f, Scale);
        }
        RootValue?.PaintTree(TargetDrawList, LogicalRect);
        ActivePopupValue?.PaintTree(TargetDrawList, LogicalRect);
        if (EmbeddingParent is null)
        {
            PaintActiveDragPreview(TargetDrawList, LogicalRect);
        }
        if (UseScale)
        {
            TargetDrawList.PopTransform();
        }
        PaintDirty = false;
    }

    internal void AdvanceEmbeddedAnimation(float DeltaSeconds, ref bool KeepAnimating)
    {
        var Step = MathF.Max(0.001f, DeltaSeconds);
        RootValue?.AdvanceAnimation(Step, ref KeepAnimating);
        ActivePopupValue?.AdvanceAnimation(Step, ref KeepAnimating);
    }

    internal void ClearHoverState()
    {
        UpdateHover(null);
        UpdateBehaviorHoverChain(null);
    }

    internal (int TextureId, int Width, int Height) ResolveTexture(string AssetUriOrPath)
    {
        if (string.IsNullOrWhiteSpace(AssetUriOrPath))
        {
            return default;
        }
        (int TextureId, int Width, int Height) Cached;
        if (TextureCache.TryGetValue(AssetUriOrPath, out Cached))
        {
            return Cached;
        }
        var Resolved = TexturePathResolver?.Invoke(AssetUriOrPath) ?? AssetUriOrPath;
        var Id = NativeUiBridge.RegisterTexture(Resolved, out var W, out var H);
        if (Id > 0)
        {
            var Info = (Id, W, H);
            TextureCache[AssetUriOrPath] = Info;
            return Info;
        }
        return default;
    }

    internal void CapturePointer(UiWidget Widget)
    {
        CapturedWidget = Widget;
        PressedWidget = Widget;
        Widget.IsPressed = true;
        MarkPaintDirty();
    }

    internal void ReleasePointerCapture(UiWidget Widget)
    {
        if (ReferenceEquals(CapturedWidget, Widget))
        {
            CapturedWidget = null;
        }
        if (ReferenceEquals(PressedWidget, Widget))
        {
            PressedWidget.IsPressed = false;
            PressedWidget = null;
        }
        MarkPaintDirty();
    }

    internal void NotifyWidgetDetached(UiWidget Widget)
    {
        if (ReferenceEquals(CapturedWidget, Widget))
        {
            CapturedWidget = null;
        }
        if (ReferenceEquals(PressedWidget, Widget))
        {
            PressedWidget.IsPressed = false;
            PressedWidget = null;
        }
        if (ReferenceEquals(HoveredWidget, Widget))
        {
            HoveredWidget.IsHovered = false;
            HoveredWidget = null;
        }
        if (ReferenceEquals(FocusedWidget, Widget))
        {
            FocusedWidget.IsFocused = false;
            FocusedWidget = null;
        }
        if (ReferenceEquals(DragCandidateWidget, Widget))
        {
            DragCandidateWidget = null;
            DragCandidateBehavior = null;
        }
        if (ReferenceEquals(CurrentDropTargetWidget, Widget))
        {
            CurrentDropTargetWidget = null;
            CurrentDropTargetBehavior = null;
            CurrentDropTargetCanAccept = false;
        }
    }

    public void Focus(UiWidget? Widget)
    {
        if (ReferenceEquals(FocusedWidget, Widget))
        {
            return;
        }
        if (FocusedWidget is not null)
        {
            var Previous = FocusedWidget;
            Previous.IsFocused = false;
            FocusedWidget = null;
            Previous.OnFocusLost();
        }
        if (Widget is not null && Widget.Focusable && Widget.Enabled && Widget.Visible)
        {
            FocusedWidget = Widget;
            Widget.IsFocused = true;
            Widget.OnFocusGained();
        }
        MarkPaintDirty();
    }

    internal void OpenPopup(UiWidget Popup, UiRect AnchorBounds)
    {
        if (EmbeddingParent is not null)
        {
            var Scale = MathF.Max(0.01f, CurrentScale);
            var TranslatedAnchor = new UiRect(
                EmbeddedBoundsInParent.X + AnchorBounds.X * Scale,
                EmbeddedBoundsInParent.Y + AnchorBounds.Y * Scale,
                AnchorBounds.Width * Scale,
                AnchorBounds.Height * Scale);
            DelegatedPopup = Popup;
            EmbeddingParent.OpenPopup(Popup, TranslatedAnchor);
            return;
        }
        var PreviousPopup = ActivePopupValue;
        if (PreviousPopup is not null)
        {
            if (CapturedWidget is not null && IsDescendantOrSelf(CapturedWidget, PreviousPopup))
            {
                CapturedWidget.OnPointerCancel();
                CapturedWidget = null;
            }
            if (FocusedWidget is not null && IsDescendantOrSelf(FocusedWidget, PreviousPopup))
            {
                Focus(null);
            }
            PreviousPopup.AttachHostRecursive(null);
            ActivePopupValue = null;
            var PreviousMenu = PreviousPopup as UiPopupMenuWidget;
            if (PreviousMenu is not null)
            {
                PreviousMenu.NotifyDismissedFromHost();
            }
        }
        ActivePopupValue = Popup;
        ActivePopupAnchor = AnchorBounds;
        Popup.AttachHostRecursive(this);
        MarkLayoutDirty();
    }

    public void ShowContextMenu(float LogicalX, float LogicalY, IReadOnlyList<UiPopupMenuItem> Items)
    {
        if (Items is null || Items.Count == 0)
        {
            return;
        }
        var Menu = new UiPopupMenuWidget(Items);
        OpenPopup(Menu, new UiRect(LogicalX, LogicalY, 0.0f, 0.0f));
        var FocusHost = Menu.Host ?? this;
        FocusHost.Focus(Menu);
    }

    internal void ClosePopup()
    {
        if (ActivePopupValue is null)
        {
            if (DelegatedPopup is not null)
            {
                var ClosingDelegated = DelegatedPopup;
                DelegatedPopup = null;
                if (EmbeddingParent is not null && ReferenceEquals(EmbeddingParent.ActivePopup, ClosingDelegated))
                {
                    EmbeddingParent.ClosePopup();
                }
            }
            return;
        }
        var Closing = ActivePopupValue;
        if (CapturedWidget is not null && IsDescendantOrSelf(CapturedWidget, Closing))
        {
            CapturedWidget.OnPointerCancel();
            CapturedWidget = null;
        }
        if (FocusedWidget is not null && IsDescendantOrSelf(FocusedWidget, Closing))
        {
            Focus(null);
        }
        Closing.AttachHostRecursive(null);
        ActivePopupValue = null;
        var ClosingMenu = Closing as UiPopupMenuWidget;
        if (ClosingMenu is not null)
        {
            ClosingMenu.NotifyDismissedFromHost();
        }
        MarkLayoutDirty();
    }

    internal void RaiseAction(string Action)
    {
        if (!string.IsNullOrEmpty(Action))
        {
            ActionTriggered?.Invoke(Action);
        }
    }

    public void Update(float DeltaSeconds, float Width, float Height)
    {
        if (EmbeddingParent is not null &&
            EmbeddedBoundsInParent.Width > 0.0f &&
            EmbeddedBoundsInParent.Height > 0.0f)
        {
            Width = EmbeddedBoundsInParent.Width;
            Height = EmbeddedBoundsInParent.Height;
        }
        if (Width <= 0.0f || Height <= 0.0f)
        {
            return;
        }

        var KeepAnimating = false;
        RootValue?.AdvanceAnimation(MathF.Max(0.001f, DeltaSeconds), ref KeepAnimating);
        ActivePopupValue?.AdvanceAnimation(MathF.Max(0.001f, DeltaSeconds), ref KeepAnimating);

        var NextScale = ComputeScale(Width, Height);
        if (!SubmittedOnce || LayoutDirty ||
            MathF.Abs(LastWidth - Width) > 0.25f || MathF.Abs(LastHeight - Height) > 0.25f ||
            MathF.Abs(CurrentScale - NextScale) > 0.0005f)
        {
            LastWidth = Width;
            LastHeight = Height;
            CurrentScale = NextScale;
            PerformLayout(Width / CurrentScale, Height / CurrentScale);
            LayoutDirty = false;
            PaintDirty = true;
        }

        if (!SubmittedOnce || PaintDirty || KeepAnimating)
        {
            RenderAndSubmit(Width, Height);
            PaintDirty = false;
            SubmittedOnce = true;
        }
    }

    public UiWidget? FindById(string Id)
    {
        if (string.IsNullOrEmpty(Id))
        {
            return null;
        }
        return FindRecursive(RootValue, Id) ?? FindRecursive(ActivePopupValue, Id);
    }

    public bool SimulatePointer(
        UiPointerEventKind Kind,
        int X,
        int Y,
        uint Button = 0,
        uint Buttons = 0,
        uint Modifiers = 0,
        float WheelX = 0.0f,
        float WheelY = 0.0f)
    {
        bool Handled;
        string Fragment;
        var Accepted = DispatchPointer(
            (uint)Kind,
            X,
            Y,
            Button,
            Buttons,
            Modifiers,
            WheelX,
            WheelY,
            string.Empty,
            out Handled,
            out Fragment);
        return Accepted && Handled;
    }

    public bool SimulateKey(
        UiKeyEventKind Kind,
        uint KeyCode = 0,
        uint Modifiers = 0,
        string Text = "")
    {
        bool Handled;
        string Fragment;
        var Accepted = DispatchKey(
            (uint)Kind,
            KeyCode,
            Modifiers,
            Text ?? string.Empty,
            out Handled,
            out Fragment);
        return Accepted && Handled;
    }

    public void ForceLayoutAndPaint(float Width, float Height, out double LayoutMs, out double PaintMs)
    {
        LayoutMs = 0.0;
        PaintMs = 0.0;
        if (Width <= 0.0f || Height <= 0.0f)
        {
            return;
        }
        LastWidth = Width;
        LastHeight = Height;
        CurrentScale = ComputeScale(Width, Height);

        var LayoutStart = Stopwatch.GetTimestamp();
        PerformLayout(Width / CurrentScale, Height / CurrentScale);
        var LayoutEnd = Stopwatch.GetTimestamp();
        LayoutDirty = false;

        var PaintStart = Stopwatch.GetTimestamp();
        RenderAndSubmit(Width, Height);
        var PaintEnd = Stopwatch.GetTimestamp();
        PaintDirty = false;
        SubmittedOnce = true;

        LayoutMs = (LayoutEnd - LayoutStart) * 1000.0 / Stopwatch.Frequency;
        PaintMs = (PaintEnd - PaintStart) * 1000.0 / Stopwatch.Frequency;
    }

    internal bool DispatchPointer(
        uint EventKind,
        int X,
        int Y,
        uint Button,
        uint Buttons,
        uint Modifiers,
        float WheelX,
        float WheelY,
        string ExpectedElementId,
        out bool Handled,
        out string ResultFragment)
    {
        Handled = false;
        if (LastWidth > 0.0f && LastHeight > 0.0f && LayoutDirty)
        {
            CurrentScale = ComputeScale(LastWidth, LastHeight);
            PerformLayout(LastWidth / CurrentScale, LastHeight / CurrentScale);
            LayoutDirty = false;
            PaintDirty = true;
        }

        var Scale = MathF.Max(0.01f, CurrentScale);
        var Fx = X / Scale;
        var Fy = Y / Scale;

        if (EventKind == 5)
        {
            Focus(null);
            ClosePopup();
            UpdateHover(null);
            UpdateBehaviorHoverChain(null);
            FlushPendingLayoutAndPaint();
            Handled = true;
            ResultFragment = BuildPointerFragment(null, []);
            return true;
        }

        if (EventKind == 3)
        {
            UpdateBehaviorHoverChain(null);
            ReleaseActiveBehaviorPointers(Fx, Fy, Button);
            CancelActiveDrag();
            if (CapturedWidget is not null)
            {
                var Cancelled = CapturedWidget;
                Cancelled.OnPointerCancel();
                ReleasePointerCapture(Cancelled);
                Handled = true;
            }
            FlushPendingLayoutAndPaint();
            ResultFragment = BuildPointerFragment(CapturedWidget, []);
            return true;
        }

        if (EventKind == 1 && ActivePopupValue is not null && !ActivePopupValue.ClipBounds.Contains(Fx, Fy))
        {
            IsClosingPopupOnPointerDown = true;
            LastPopupDismissPointerX = Fx;
            LastPopupDismissPointerY = Fy;
            ClosePopup();
            IsClosingPopupOnPointerDown = false;
            PerformLayout(MathF.Max(1.0f, LastWidth / Scale), MathF.Max(1.0f, LastHeight / Scale));
        }

        UiWidget? RawTarget = null;
        if (ActiveDragPayload is not null && ActivePopupValue is null && RootValue is not null)
        {
            RawTarget = RootValue.HitTest(Fx, Fy);
        }
        else if (CapturedWidget is not null)
        {
            RawTarget = CapturedWidget;
        }
        else if (ActivePopupValue is not null)
        {
            RawTarget = ActivePopupValue.HitTest(Fx, Fy);
        }
        if (RawTarget is null && RootValue is not null)
        {
            RawTarget = RootValue.HitTest(Fx, Fy);
        }

        var InteractiveTarget = FindInteractiveAncestor(RawTarget);
        var TargetId = RawTarget is null ? string.Empty : ResolveElementId(RawTarget);
        var InteractiveTargetId = InteractiveTarget is null ? string.Empty : ResolveElementId(InteractiveTarget);
        var SemanticTargetId = RawTarget?.ResolveSemanticTargetId(HostId, Fx, Fy)
            ?? InteractiveTarget?.ResolveSemanticTargetId(HostId, Fx, Fy);
        var MatchedInteractive = false;
        var MatchedSemantic = false;
        if (!string.IsNullOrEmpty(ExpectedElementId))
        {
            var EmbeddedRaw = RawTarget as UiEmbeddedHostWidget;
            string? EmbeddedMatchedId = null;
            var MatchedEmbedded = EmbeddedRaw is not null &&
                EmbeddedRaw.MatchesExpectedTarget(Fx, Fy, ExpectedElementId, out EmbeddedMatchedId);
            if (MatchedEmbedded)
            {
                SemanticTargetId = EmbeddedMatchedId;
                MatchedSemantic = true;
            }
            else if (!string.IsNullOrEmpty(SemanticTargetId) &&
                string.Equals(SemanticTargetId, ExpectedElementId, StringComparison.Ordinal))
            {
                MatchedSemantic = true;
            }
            else if (string.Equals(TargetId, ExpectedElementId, StringComparison.Ordinal))
            {
                MatchedInteractive = false;
            }
            else if (InteractiveTarget is not null &&
                string.Equals(InteractiveTargetId, ExpectedElementId, StringComparison.Ordinal))
            {
                MatchedInteractive = true;
            }
            else
            {
                var ActualId = !string.IsNullOrEmpty(SemanticTargetId)
                    ? SemanticTargetId
                    : (!string.IsNullOrEmpty(InteractiveTargetId) ? InteractiveTargetId : TargetId);
                ResultFragment = $"UI_TARGET_CHANGED|expectedElementId|{ExpectedElementId}|{ActualId}|1";
                return false;
            }
        }

        UiWidget? DragWidgetProbe;
        UiBehaviorBase? DragBehProbe;
        var HasDragCandidateOnDown = EventKind == 1 && Button == 1 && TryFindDragSource(RawTarget, out DragWidgetProbe, out DragBehProbe);
        var HasContextOnRightDown = EventKind == 1 && Button == 2 && HasContextMenuAncestor(RawTarget);
        if (EventKind == 1 && InteractiveTarget is null && !HasDragCandidateOnDown && !HasContextOnRightDown)
        {
            ResultFragment = $"UI_TARGET_NOT_INTERACTIVE|x,y|an interactive hit target|{TargetId}|0";
            return false;
        }

        UpdateHover(InteractiveTarget);
        UpdateBehaviorHoverChain(RawTarget);

        if (EventKind == 0)
        {
            if (ActiveDragPayload is not null)
            {
                DragCursorX = Fx;
                DragCursorY = Fy;
                UpdateDragHoverTarget(RawTarget, Fx, Fy);
                Handled = true;
                MarkPaintDirty();
            }
            else if ((Buttons & 1) != 0 && (DragCandidateWidget is not null || DragCandidateBehavior is not null))
            {
                var Dx = Fx - DragStartX;
                var Dy = Fy - DragStartY;
                if (Dx * Dx + Dy * Dy >= 36.0f)
                {
                    var Payload = TryInvokeBeginDrag(DragCandidateWidget, DragCandidateBehavior, DragStartX, DragStartY);
                    if (Payload is not null)
                    {
                        if (CapturedWidget is not null)
                        {
                            CapturedWidget.OnPointerCancel();
                            ReleasePointerCapture(CapturedWidget);
                        }
                        ActiveDragPayload = Payload;
                        ActiveDragSourceWidget = DragCandidateWidget;
                        ActiveDragSourceBehavior = DragCandidateBehavior;
                        DragCandidateWidget = null;
                        DragCandidateBehavior = null;
                        DragCursorX = Fx;
                        DragCursorY = Fy;
                        UpdateDragHoverTarget(RawTarget, Fx, Fy);
                        Handled = true;
                        MarkPaintDirty();
                    }
                    else
                    {
                        DragCandidateWidget = null;
                        DragCandidateBehavior = null;
                    }
                }
            }

            if (!Handled)
            {
                if (CapturedWidget is not null)
                {
                    Handled = CapturedWidget.OnPointerMove(Fx, Fy, Buttons, Modifiers);
                }
                else if (InteractiveTarget is not null)
                {
                    Handled = InteractiveTarget.OnPointerMove(Fx, Fy, Buttons, Modifiers);
                }
            }
        }
        else if (EventKind == 1)
        {
            UiWidget? SourceWidget;
            UiBehaviorBase? SourceBehavior;
            if (Button == 1 && TryFindDragSource(RawTarget, out SourceWidget, out SourceBehavior))
            {
                DragCandidateWidget = SourceWidget;
                DragCandidateBehavior = SourceBehavior;
                DragStartX = Fx;
                DragStartY = Fy;
            }
            if (InteractiveTarget is not null && InteractiveTarget.Enabled)
            {
                Focus(InteractiveTarget.Focusable ? InteractiveTarget : null);
                Handled = InteractiveTarget.OnPointerDown(Fx, Fy, Button, Modifiers);
                NotifyActiveBehaviorPointerDown(RawTarget, Fx, Fy, Button);
                if (!Handled && HasContextOnRightDown)
                {
                    Handled = true;
                }
                if (Handled)
                {
                    MarkPaintDirty();
                }
            }
            else if (HasDragCandidateOnDown || HasContextOnRightDown)
            {
                if (HasDragCandidateOnDown)
                {
                    NotifyActiveBehaviorPointerDown(RawTarget, Fx, Fy, Button);
                }
                Handled = true;
                MarkPaintDirty();
            }
        }
        else if (EventKind == 2)
        {
            DragCandidateWidget = null;
            DragCandidateBehavior = null;
            if (ActiveDragPayload is not null && Button == 1)
            {
                UpdateDragHoverTarget(RawTarget, Fx, Fy);
                CompleteActiveDrag(Fx, Fy);
                Handled = true;
                MarkPaintDirty();
            }
            else
            {
                var UpTarget = CapturedWidget ?? InteractiveTarget;
                if (UpTarget is not null)
                {
                    Handled = UpTarget.OnPointerUp(Fx, Fy, Button, Modifiers);
                    MarkPaintDirty();
                }
                if (!Handled && Button == 2 && TryHandleRightClickOrContextMenu(RawTarget, Fx, Fy))
                {
                    Handled = true;
                }
            }
            ReleaseActiveBehaviorPointers(Fx, Fy, Button);
        }
        else if (EventKind == 4)
        {
            for (var Cursor = RawTarget; Cursor is not null; Cursor = Cursor.Parent)
            {
                if (Cursor.Enabled && Cursor.Visible && Cursor.OnWheel(Fx, Fy, WheelX, WheelY, Modifiers))
                {
                    Handled = true;
                    break;
                }
            }
        }

        if (LastWidth > 0.0f && LastHeight > 0.0f && LayoutDirty)
        {
            CurrentScale = ComputeScale(LastWidth, LastHeight);
            PerformLayout(LastWidth / CurrentScale, LastHeight / CurrentScale);
            LayoutDirty = false;
            PaintDirty = true;
        }
        if (PaintDirty && LastWidth > 0.0f && LastHeight > 0.0f)
        {
            RenderAndSubmit(LastWidth, LastHeight);
            PaintDirty = false;
            SubmittedOnce = true;
        }

        var FragmentTarget = InteractiveTarget ?? RawTarget;
        if (!string.IsNullOrEmpty(ExpectedElementId) &&
            !MatchedInteractive &&
            !MatchedSemantic &&
            RawTarget is not null &&
            string.Equals(TargetId, ExpectedElementId, StringComparison.Ordinal))
        {
            FragmentTarget = RawTarget;
        }
        var Path = BuildEventPath(FragmentTarget);
        if (!string.IsNullOrEmpty(SemanticTargetId))
        {
            var FullPath = new string[Path.Length + 1];
            FullPath[0] = SemanticTargetId;
            Array.Copy(Path, 0, FullPath, 1, Path.Length);
            Path = FullPath;
        }
        ResultFragment = BuildPointerFragment(FragmentTarget, Path, SemanticTargetId);
        return true;
    }

    internal bool DispatchKey(
        uint EventKind,
        uint KeyCode,
        uint Modifiers,
        string TextUtf8,
        out bool Handled,
        out string ResultFragment)
    {
        Handled = false;
        if (FocusedWidget is null || !FocusedWidget.Enabled || !FocusedWidget.Visible)
        {
            if (EventKind == 0)
            {
                if (KeyCode == 0x1B &&
                    CapturedWidget is not null &&
                    CapturedWidget.Enabled &&
                    CapturedWidget.Visible)
                {
                    Handled = CapturedWidget.OnKeyDown(KeyCode, Modifiers);
                }
                if (!Handled && KeyCode == 0x1B && ActiveDragPayload is not null)
                {
                    CancelActiveDrag();
                    Handled = true;
                }
                else if (!Handled && KeyCode == 0x1B && ActivePopupValue is not null)
                {
                    ClosePopup();
                    Handled = true;
                }
                else if (!Handled && KeyCode == 0x09 && AdvanceFocusTab((Modifiers & 2) != 0))
                {
                    Handled = true;
                }
                if (Handled)
                {
                    FlushPendingLayoutAndPaint();
                    var RecoveredFocus = FocusedWidget;
                    var RecoveredFocusId = ResolveEffectiveFocusedElementId() ?? string.Empty;
                    ResultFragment = BuildKeyFragment(string.Empty, RecoveredFocusId, BuildEventPath(RecoveredFocus));
                    return true;
                }
            }
            ResultFragment = "UI_TARGET_NOT_INTERACTIVE|focus|a focused element|none|0";
            return false;
        }

        var FocusBeforeId = ResolveEffectiveFocusedElementId() ?? string.Empty;
        if (EventKind == 0)
        {
            if (KeyCode == 0x1B &&
                CapturedWidget is not null &&
                !ReferenceEquals(CapturedWidget, FocusedWidget) &&
                CapturedWidget.Enabled &&
                CapturedWidget.Visible)
            {
                Handled = CapturedWidget.OnKeyDown(KeyCode, Modifiers);
            }
            if (!Handled && KeyCode == 0x1B && ActiveDragPayload is not null)
            {
                CancelActiveDrag();
                Handled = true;
            }
            else if (!Handled)
            {
                Handled = FocusedWidget.OnKeyDown(KeyCode, Modifiers);
            }
            if (!Handled && KeyCode == 0x1B && ActivePopupValue is not null)
            {
                ClosePopup();
                Handled = true;
            }
            if (!Handled && KeyCode == 0x09)
            {
                Handled = AdvanceFocusTab((Modifiers & 2) != 0);
            }
        }
        else if (EventKind == 1)
        {
            Handled = FocusedWidget.OnKeyUp(KeyCode, Modifiers);
        }
        else if (EventKind == 2)
        {
            Handled = FocusedWidget.OnTextInput(TextUtf8);
        }

        FlushPendingLayoutAndPaint();

        var FocusAfter = FocusedWidget;
        var FocusAfterId = ResolveEffectiveFocusedElementId() ?? string.Empty;
        var Path = BuildEventPath(FocusAfter);
        ResultFragment = BuildKeyFragment(FocusBeforeId, FocusAfterId, Path);
        return true;
    }

    private void FlushPendingLayoutAndPaint()
    {
        if (LastWidth > 0.0f && LastHeight > 0.0f && LayoutDirty)
        {
            CurrentScale = ComputeScale(LastWidth, LastHeight);
            PerformLayout(LastWidth / CurrentScale, LastHeight / CurrentScale);
            LayoutDirty = false;
            PaintDirty = true;
        }
        if (PaintDirty && LastWidth > 0.0f && LastHeight > 0.0f)
        {
            RenderAndSubmit(LastWidth, LastHeight);
            PaintDirty = false;
            SubmittedOnce = true;
        }
    }

    public string DescribeHostJson(string HostKind = "runtime")
    {
        var FocusId = ResolveEffectiveFocusedElementId();
        var HoverId = ResolveEffectiveHoveredElementId();
        var CaptureId = ResolveEffectiveCaptureElementId();
        var InteractionJson = FindActiveInteractionJson();

        var Builder = new StringBuilder(2048);
        Builder.Append("{\"hostId\":").Append(JsonQuote(HostId));
        Builder.Append(",\"rootId\":").Append(JsonQuote(HostId));
        Builder.Append(",\"kind\":").Append(JsonQuote(HostKind));
        Builder.Append(",\"bounds\":{\"x\":0,\"y\":0,\"width\":").Append(UiColorUtilities.FormatFloat(MathF.Max(0.0f, LastWidth)));
        Builder.Append(",\"height\":").Append(UiColorUtilities.FormatFloat(MathF.Max(0.0f, LastHeight))).Append('}');
        Builder.Append(",\"contentScale\":").Append(UiColorUtilities.FormatFloat(CurrentScale)).Append(",\"visible\":true");
        Builder.Append(",\"focusedElementId\":").Append(FocusId is null ? "null" : JsonQuote(FocusId));
        Builder.Append(",\"hoveredElementId\":").Append(HoverId is null ? "null" : JsonQuote(HoverId));
        Builder.Append(",\"pointerCapture\":");
        if (CaptureId is null)
        {
            Builder.Append("null");
        }
        else
        {
            Builder.Append("{\"pointerId\":0,\"elementId\":").Append(JsonQuote(CaptureId)).Append('}');
        }
        Builder.Append(",\"elements\":[");
        AppendElementsJson(Builder);
        Builder.Append("],\"interaction\":");
        Builder.Append(string.IsNullOrEmpty(InteractionJson) ? "null" : InteractionJson);
        Builder.Append('}');
        return Builder.ToString();
    }

    public string DescribeCanvasSnapshotJson()
    {
        var FocusId = ResolveEffectiveFocusedElementId();
        var HoverId = ResolveEffectiveHoveredElementId();
        var CaptureId = ResolveEffectiveCaptureElementId();
        var InteractionJson = FindActiveInteractionJson();

        var Builder = new StringBuilder(2048);
        Builder.Append("{\"focusedElementId\":").Append(FocusId is null ? "null" : JsonQuote(FocusId));
        Builder.Append(",\"hoveredElementId\":").Append(HoverId is null ? "null" : JsonQuote(HoverId));
        Builder.Append(",\"captureElementId\":").Append(CaptureId is null ? "null" : JsonQuote(CaptureId));
        Builder.Append(",\"interaction\":");
        Builder.Append(string.IsNullOrEmpty(InteractionJson) ? "null" : InteractionJson);
        Builder.Append(",\"elements\":[");
        AppendElementsJson(Builder);
        Builder.Append("]}");
        return Builder.ToString();
    }

    internal string? FindActiveInteractionJson()
    {
        if (FlatElements.Count > 0)
        {
            for (var I = 0; I < FlatElements.Count; I++)
            {
                var Interaction = FlatElements[I].DescribeInteractionJson();
                if (!string.IsNullOrEmpty(Interaction))
                {
                    return Interaction;
                }
            }
            return null;
        }
        return FindInteractionRecursive(RootValue) ?? FindInteractionRecursive(ActivePopupValue);
    }

    internal string? ResolveEffectiveFocusedElementId()
    {
        if (FocusedWidget is null)
        {
            return null;
        }
        var Embedded = FocusedWidget as UiEmbeddedHostWidget;
        if (Embedded is not null)
        {
            return Embedded.ChildHost.ResolveEffectiveFocusedElementId() ?? ResolveElementId(Embedded);
        }
        return ResolveElementId(FocusedWidget);
    }

    internal string? ResolveEffectiveHoveredElementId()
    {
        if (HoveredWidget is null)
        {
            return null;
        }
        var Embedded = HoveredWidget as UiEmbeddedHostWidget;
        if (Embedded is not null)
        {
            return Embedded.ChildHost.ResolveEffectiveHoveredElementId() ?? ResolveElementId(Embedded);
        }
        return ResolveElementId(HoveredWidget);
    }

    internal string? ResolveEffectiveCaptureElementId()
    {
        if (CapturedWidget is null)
        {
            return null;
        }
        var Embedded = CapturedWidget as UiEmbeddedHostWidget;
        if (Embedded is not null)
        {
            return Embedded.ChildHost.ResolveEffectiveCaptureElementId() ?? ResolveElementId(Embedded);
        }
        return ResolveElementId(CapturedWidget);
    }

    internal string? ResolveHitElementId(float LogicalX, float LogicalY)
    {
        if (LastWidth > 0.0f && LastHeight > 0.0f && LayoutDirty)
        {
            EnsureEmbeddedLayout(LastWidth, LastHeight);
        }
        var Scale = MathF.Max(0.01f, CurrentScale);
        var Fx = LogicalX / Scale;
        var Fy = LogicalY / Scale;
        UiWidget? RawTarget = null;
        if (ActivePopupValue is not null)
        {
            RawTarget = ActivePopupValue.HitTest(Fx, Fy);
        }
        if (RawTarget is null && RootValue is not null)
        {
            RawTarget = RootValue.HitTest(Fx, Fy);
        }
        if (RawTarget is null)
        {
            return null;
        }
        var InteractiveTarget = FindInteractiveAncestor(RawTarget);
        var SemanticTargetId = RawTarget.ResolveSemanticTargetId(HostId, Fx, Fy)
            ?? InteractiveTarget?.ResolveSemanticTargetId(HostId, Fx, Fy);
        if (!string.IsNullOrEmpty(SemanticTargetId))
        {
            return SemanticTargetId;
        }
        if (InteractiveTarget is not null)
        {
            return ResolveElementId(InteractiveTarget);
        }
        return ResolveElementId(RawTarget);
    }

    internal bool MatchesExpectedTarget(
        float LogicalX,
        float LogicalY,
        string ExpectedElementId,
        out string? MatchedId)
    {
        MatchedId = null;
        if (string.IsNullOrEmpty(ExpectedElementId))
        {
            return false;
        }
        if (LastWidth > 0.0f && LastHeight > 0.0f && LayoutDirty)
        {
            EnsureEmbeddedLayout(LastWidth, LastHeight);
        }
        var Scale = MathF.Max(0.01f, CurrentScale);
        var Fx = LogicalX / Scale;
        var Fy = LogicalY / Scale;
        UiWidget? RawTarget = null;
        if (ActivePopupValue is not null)
        {
            RawTarget = ActivePopupValue.HitTest(Fx, Fy);
        }
        if (RawTarget is null && RootValue is not null)
        {
            RawTarget = RootValue.HitTest(Fx, Fy);
        }
        if (RawTarget is null)
        {
            return false;
        }
        var NestedEmbedded = RawTarget as UiEmbeddedHostWidget;
        if (NestedEmbedded is not null)
        {
            if (NestedEmbedded.MatchesExpectedTarget(Fx, Fy, ExpectedElementId, out MatchedId))
            {
                return true;
            }
        }
        var InteractiveTarget = FindInteractiveAncestor(RawTarget);
        var SemanticTargetId = RawTarget.ResolveSemanticTargetId(HostId, Fx, Fy)
            ?? InteractiveTarget?.ResolveSemanticTargetId(HostId, Fx, Fy);
        if (!string.IsNullOrEmpty(SemanticTargetId) &&
            string.Equals(SemanticTargetId, ExpectedElementId, StringComparison.Ordinal))
        {
            MatchedId = SemanticTargetId;
            return true;
        }
        var TargetId = ResolveElementId(RawTarget);
        if (string.Equals(TargetId, ExpectedElementId, StringComparison.Ordinal))
        {
            MatchedId = TargetId;
            return true;
        }
        if (InteractiveTarget is not null)
        {
            var InteractiveId = ResolveElementId(InteractiveTarget);
            if (string.Equals(InteractiveId, ExpectedElementId, StringComparison.Ordinal))
            {
                MatchedId = InteractiveId;
                return true;
            }
        }
        return false;
    }

    private static string? FindInteractionRecursive(UiWidget? Current)
    {
        if (Current is null)
        {
            return null;
        }
        var Interaction = Current.DescribeInteractionJson();
        if (!string.IsNullOrEmpty(Interaction))
        {
            return Interaction;
        }
        for (var I = 0; I < Current.Children.Count; I++)
        {
            var ChildInteraction = FindInteractionRecursive(Current.Children[I]);
            if (!string.IsNullOrEmpty(ChildInteraction))
            {
                return ChildInteraction;
            }
        }
        return null;
    }

    private void PerformLayout(float Width, float Height)
    {
        var FullRect = new UiRect(0.0f, 0.0f, Width, Height);
        if (RootValue is not null)
        {
            RootValue.Measure(new UiSize(Width, Height));
            RootValue.Arrange(FullRect, FullRect);
        }
        if (ActivePopupValue is not null)
        {
            var Desired = ActivePopupValue.Measure(new UiSize(Width, Height));
            var PopupW = MathF.Min(Width, Desired.Width);
            var PopupH = MathF.Min(Height, Desired.Height);
            var Px = Math.Clamp(ActivePopupAnchor.X, 0.0f, MathF.Max(0.0f, Width - PopupW));
            var Py = ActivePopupAnchor.Bottom + 2.0f;
            if (Py + PopupH > Height)
            {
                if (ActivePopupAnchor.Y - PopupH - 2.0f >= 0.0f)
                {
                    Py = ActivePopupAnchor.Y - PopupH - 2.0f;
                }
                else if (ActivePopupAnchor.Height > 0.0f && Py < Height)
                {
                    PopupH = MathF.Max(1.0f, Height - Py);
                }
                else
                {
                    Py = Math.Clamp(Py, 0.0f, MathF.Max(0.0f, Height - PopupH));
                }
            }
            else
            {
                Py = Math.Clamp(Py, 0.0f, MathF.Max(0.0f, Height - PopupH));
            }
            var PopupRect = new UiRect(Px, Py, PopupW, PopupH);
            ActivePopupValue.Arrange(PopupRect, FullRect);
        }
        AssignSnapshotIds();
    }

    private void RenderAndSubmit(float Width, float Height)
    {
        if (EmbeddedOnly || EmbeddingParent is not null)
        {
            EmbeddingParent?.MarkPaintDirty();
            return;
        }
        DrawList.Clear();
        var Scale = MathF.Max(0.01f, CurrentScale);
        var LogicalRect = new UiRect(0.0f, 0.0f, Width / Scale, Height / Scale);
        var UseScale = MathF.Abs(Scale - 1.0f) > 0.001f;
        if (UseScale)
        {
            DrawList.PushTransform(0.0f, 0.0f, Scale);
        }
        RootValue?.PaintTree(DrawList, LogicalRect);
        ActivePopupValue?.PaintTree(DrawList, LogicalRect);
        PaintActiveDragPreview(DrawList, LogicalRect);
        PaintEmbeddedDragPreviews(DrawList, LogicalRect);
        if (UseScale)
        {
            DrawList.PopTransform();
        }
        DrawList.PinAndSubmit(HostId, SlotId, Width, Height);
        LastDrawCommandCount = DrawList.CommandCount;
        LastVertexCount = DrawList.VertexCount;
        LastIndexCount = DrawList.IndexCount;

        var Snapshot = string.Equals(HostId, "game", StringComparison.Ordinal)
            ? DescribeHostJson("runtime")
            : DescribeCanvasSnapshotJson();
        if (!string.Equals(Snapshot, LastPublishedSnapshot, StringComparison.Ordinal))
        {
            LastPublishedSnapshot = Snapshot;
            NativeUiBridge.PublishSnapshot(HostId, SlotId, Snapshot);
        }
    }

    private void AssignSnapshotIds()
    {
        FlatElements.Clear();
        var CurrentEmbedded = MountedEmbeddedHosts.Count > 0 ? new HashSet<UiEmbeddedHostWidget>() : null;
        var Counter = 0;
        var Prefix = string.Equals(HostId, "game", StringComparison.Ordinal)
            ? "host/game/id/"
            : $"host/{HostId}/canvas/{SlotId}/";

        void Visit(UiWidget Widget)
        {
            Counter++;
            var CustomId = Widget.ResolveCustomSnapshotId(HostId);
            if (!string.IsNullOrEmpty(CustomId))
            {
                Widget.AssignedSnapshotId = CustomId;
            }
            else
            {
                var LocalId = !string.IsNullOrEmpty(Widget.Id) ? Widget.Id : "widget-" + Counter;
                Widget.AssignedSnapshotId = string.Equals(HostId, "game", StringComparison.Ordinal)
                    ? "host/game/id/" + LocalId
                    : !string.IsNullOrEmpty(Widget.Id)
                        ? $"host/{HostId}/id/{Widget.Id}"
                        : Prefix + LocalId;
            }
            FlatElements.Add(Widget);
            var EmbeddedWidget = Widget as UiEmbeddedHostWidget;
            if (EmbeddedWidget is not null)
            {
                MountedEmbeddedHosts.Add(EmbeddedWidget);
                CurrentEmbedded?.Add(EmbeddedWidget);
            }
            for (var I = 0; I < Widget.Children.Count; I++)
            {
                Visit(Widget.Children[I]);
            }
        }

        if (RootValue is not null)
        {
            Visit(RootValue);
        }
        if (ActivePopupValue is not null)
        {
            Visit(ActivePopupValue);
        }
        if (CurrentEmbedded is not null)
        {
            List<UiEmbeddedHostWidget>? Removed = null;
            foreach (var Previous in MountedEmbeddedHosts)
            {
                if (!CurrentEmbedded.Contains(Previous))
                {
                    if (Removed is null)
                    {
                        Removed = new List<UiEmbeddedHostWidget>();
                    }
                    Removed.Add(Previous);
                }
            }
            if (Removed is not null)
            {
                for (var I = 0; I < Removed.Count; I++)
                {
                    var Detaching = Removed[I];
                    MountedEmbeddedHosts.Remove(Detaching);
                    Detaching.DetachFromParentHost(this);
                }
            }
        }
    }

    private void DetachAllMountedEmbeddedHosts()
    {
        if (MountedEmbeddedHosts.Count == 0)
        {
            return;
        }
        var Snapshot = MountedEmbeddedHosts.ToArray();
        MountedEmbeddedHosts.Clear();
        for (var I = 0; I < Snapshot.Length; I++)
        {
            Snapshot[I].DetachFromParentHost(this);
        }
    }

    internal void AppendEmbeddedElementsJson(
        StringBuilder Builder,
        string ParentHostId,
        string? EmbeddedWidgetSnapshotId,
        UiRect EmbeddedBounds,
        UiRect ParentClipBounds,
        float ParentScale,
        ref bool NeedComma)
    {
        if (!string.IsNullOrEmpty(ParentHostId) &&
            !string.Equals(HostIdValue, ParentHostId, StringComparison.Ordinal))
        {
            HostId = ParentHostId;
        }
        if (LastWidth > 0.0f && LastHeight > 0.0f && LayoutDirty)
        {
            EnsureEmbeddedLayout(LastWidth, LastHeight);
        }
        if (FlatElements.Count == 0 && (RootValue is not null || ActivePopupValue is not null))
        {
            AssignSnapshotIds();
        }

        var ChildScale = MathF.Max(0.01f, CurrentScale);
        var CombinedScale = ChildScale * ParentScale;
        var OffsetX = EmbeddedBounds.X * ParentScale;
        var OffsetY = EmbeddedBounds.Y * ParentScale;
        var ScaledParentClip = new UiRect(
            ParentClipBounds.X * ParentScale,
            ParentClipBounds.Y * ParentScale,
            ParentClipBounds.Width * ParentScale,
            ParentClipBounds.Height * ParentScale);
        var SubBuilder = new StringBuilder(512);

        for (var I = 0; I < FlatElements.Count; I++)
        {
            if (NeedComma)
            {
                Builder.Append(',');
            }
            var W = FlatElements[I];
            var ParentId = W.Parent is not null ? W.Parent.AssignedSnapshotId : EmbeddedWidgetSnapshotId;
            var Semantic = !string.IsNullOrEmpty(W.SemanticId) ? W.SemanticId : W.Id;
            var ScaledBounds = new UiRect(
                OffsetX + W.ArrangedBounds.X * CombinedScale,
                OffsetY + W.ArrangedBounds.Y * CombinedScale,
                W.ArrangedBounds.Width * CombinedScale,
                W.ArrangedBounds.Height * CombinedScale);
            var ScaledRawClip = new UiRect(
                OffsetX + W.ClipBounds.X * CombinedScale,
                OffsetY + W.ClipBounds.Y * CombinedScale,
                W.ClipBounds.Width * CombinedScale,
                W.ClipBounds.Height * CombinedScale);
            var ScaledClip = ScaledRawClip.Intersect(ScaledParentClip);
            var VisibleNow = W.Visible && ScaledBounds.Width > 0.0f && ScaledBounds.Height > 0.0f &&
                ScaledClip.Width > 0.0f && ScaledClip.Height > 0.0f;
            var CenterX = ScaledBounds.X + ScaledBounds.Width * 0.5f;
            var CenterY = ScaledBounds.Y + ScaledBounds.Height * 0.5f;
            var HitOk = VisibleNow && W.Enabled && W.Interactive && ScaledClip.Contains(CenterX, CenterY);
            var Text = W.DescribeText();
            var Value = W.DescribeValue();
            var Action = W.DescribeAction();

            Builder.Append("{\"elementId\":").Append(JsonQuote(W.AssignedSnapshotId));
            Builder.Append(",\"parentId\":").Append(string.IsNullOrEmpty(ParentId) ? "null" : JsonQuote(ParentId));
            Builder.Append(",\"role\":").Append(JsonQuote(W.Role));
            Builder.Append(",\"semanticId\":").Append(JsonQuote(Semantic));
            Builder.Append(",\"bounds\":{\"x\":").Append(UiColorUtilities.FormatFloat(ScaledBounds.X))
                   .Append(",\"y\":").Append(UiColorUtilities.FormatFloat(ScaledBounds.Y))
                   .Append(",\"width\":").Append(UiColorUtilities.FormatFloat(ScaledBounds.Width))
                   .Append(",\"height\":").Append(UiColorUtilities.FormatFloat(ScaledBounds.Height)).Append('}');
            Builder.Append(",\"clip\":{\"x\":").Append(UiColorUtilities.FormatFloat(ScaledClip.X))
                   .Append(",\"y\":").Append(UiColorUtilities.FormatFloat(ScaledClip.Y))
                   .Append(",\"width\":").Append(UiColorUtilities.FormatFloat(ScaledClip.Width))
                   .Append(",\"height\":").Append(UiColorUtilities.FormatFloat(ScaledClip.Height)).Append('}');
            Builder.Append(",\"visible\":").Append(VisibleNow ? "true" : "false");
            Builder.Append(",\"enabled\":").Append(W.Enabled ? "true" : "false");
            Builder.Append(",\"focusable\":").Append(W.Focusable ? "true" : "false");
            Builder.Append(",\"focused\":").Append(W.IsFocused ? "true" : "false");
            Builder.Append(",\"hovered\":").Append(W.IsHovered ? "true" : "false");
            Builder.Append(",\"selected\":").Append(W.DescribeSelected() ? "true" : "false");
            Builder.Append(",\"checked\":").Append(W.DescribeChecked() ? "true" : "false");
            Builder.Append(",\"expanded\":").Append(W.DescribeExpanded() ? "true" : "false");
            Builder.Append(",\"zOrder\":").Append(W.Slot.ZOrder);
            Builder.Append(",\"hitTarget\":").Append(HitOk ? "true" : "false");
            Builder.Append(",\"text\":").Append(string.IsNullOrEmpty(Text) ? "null" : JsonQuote(Text));
            Builder.Append(",\"value\":").Append(Value is null ? "null" : JsonQuote(Value));
            Builder.Append(",\"actions\":[");
            if (!string.IsNullOrEmpty(Action))
            {
                Builder.Append(JsonQuote(Action));
            }
            Builder.Append("],\"children\":[");
            for (var C = 0; C < W.Children.Count; C++)
            {
                if (C > 0)
                {
                    Builder.Append(',');
                }
                Builder.Append(JsonQuote(W.Children[C].AssignedSnapshotId));
            }
            Builder.Append("]}");
            NeedComma = true;

            SubBuilder.Clear();
            var SubNeedComma = false;
            W.AppendSemanticChildren(SubBuilder, HostId, CombinedScale, ref SubNeedComma);
            if (SubBuilder.Length > 0)
            {
                AppendOffsetSemanticElements(Builder, SubBuilder, OffsetX, OffsetY, ScaledParentClip, ref NeedComma);
            }
        }
    }

    private static void AppendOffsetSemanticElements(
        StringBuilder Builder,
        StringBuilder RawElements,
        float OffsetX,
        float OffsetY,
        UiRect ScaledParentClip,
        ref bool NeedComma)
    {
        var ArrayJson = "[" + RawElements.ToString() + "]";
        var Parsed = JsonNode.Parse(ArrayJson) as JsonArray;
        if (Parsed is null)
        {
            return;
        }
        for (var I = 0; I < Parsed.Count; I++)
        {
            var Item = Parsed[I] as JsonObject;
            if (Item is null)
            {
                continue;
            }
            var BoundsObj = Item["bounds"] as JsonObject;
            var ClipObj = Item["clip"] as JsonObject;
            if (BoundsObj is not null)
            {
                var Bx = ReadJsonFloat(BoundsObj["x"]) + OffsetX;
                var By = ReadJsonFloat(BoundsObj["y"]) + OffsetY;
                var Bw = ReadJsonFloat(BoundsObj["width"]);
                var Bh = ReadJsonFloat(BoundsObj["height"]);
                BoundsObj["x"] = MathF.Round(Bx * 100.0f) * 0.01f;
                BoundsObj["y"] = MathF.Round(By * 100.0f) * 0.01f;
                if (ClipObj is not null)
                {
                    var Cx = ReadJsonFloat(ClipObj["x"]) + OffsetX;
                    var Cy = ReadJsonFloat(ClipObj["y"]) + OffsetY;
                    var Cw = ReadJsonFloat(ClipObj["width"]);
                    var Ch = ReadJsonFloat(ClipObj["height"]);
                    var Intersected = new UiRect(Cx, Cy, Cw, Ch).Intersect(ScaledParentClip);
                    ClipObj["x"] = MathF.Round(Intersected.X * 100.0f) * 0.01f;
                    ClipObj["y"] = MathF.Round(Intersected.Y * 100.0f) * 0.01f;
                    ClipObj["width"] = MathF.Round(Intersected.Width * 100.0f) * 0.01f;
                    ClipObj["height"] = MathF.Round(Intersected.Height * 100.0f) * 0.01f;
                    var WasVisible = Item["visible"]?.GetValue<bool>() ?? false;
                    var NowVisible = WasVisible && Intersected.Width > 0.0f && Intersected.Height > 0.0f;
                    Item["visible"] = NowVisible;
                    var WasHitTarget = Item["hitTarget"]?.GetValue<bool>() ?? false;
                    var CenterX = Bx + Bw * 0.5f;
                    var CenterY = By + Bh * 0.5f;
                    Item["hitTarget"] = WasHitTarget && NowVisible && Intersected.Contains(CenterX, CenterY);
                }
            }
            if (NeedComma)
            {
                Builder.Append(',');
            }
            Builder.Append(Item.ToJsonString());
            NeedComma = true;
        }
    }

    private static float ReadJsonFloat(JsonNode? Node)
    {
        if (Node is null)
        {
            return 0.0f;
        }
        return (float)Node.GetValue<double>();
    }

    private void AppendElementsJson(StringBuilder Builder)
    {
        var NeedComma = false;
        for (var I = 0; I < FlatElements.Count; I++)
        {
            if (NeedComma)
            {
                Builder.Append(',');
            }
            var W = FlatElements[I];
            var ParentId = W.Parent?.AssignedSnapshotId;
            var Semantic = !string.IsNullOrEmpty(W.SemanticId) ? W.SemanticId : W.Id;
            var VisibleNow = W.Visible && W.ArrangedBounds.Width > 0.0f && W.ArrangedBounds.Height > 0.0f &&
                W.ClipBounds.Width > 0.0f && W.ClipBounds.Height > 0.0f;
            var CenterX = W.ArrangedBounds.X + W.ArrangedBounds.Width * 0.5f;
            var CenterY = W.ArrangedBounds.Y + W.ArrangedBounds.Height * 0.5f;
            var HitOk = VisibleNow && W.Enabled && W.Interactive && W.ClipBounds.Contains(CenterX, CenterY);
            var Text = W.DescribeText();
            var Value = W.DescribeValue();
            var Action = W.DescribeAction();

            Builder.Append("{\"elementId\":").Append(JsonQuote(W.AssignedSnapshotId));
            Builder.Append(",\"parentId\":").Append(string.IsNullOrEmpty(ParentId) ? "null" : JsonQuote(ParentId));
            Builder.Append(",\"role\":").Append(JsonQuote(W.Role));
            Builder.Append(",\"semanticId\":").Append(JsonQuote(Semantic));
            var ScaledBounds = new UiRect(
                W.ArrangedBounds.X * CurrentScale,
                W.ArrangedBounds.Y * CurrentScale,
                W.ArrangedBounds.Width * CurrentScale,
                W.ArrangedBounds.Height * CurrentScale);
            var ScaledClip = new UiRect(
                W.ClipBounds.X * CurrentScale,
                W.ClipBounds.Y * CurrentScale,
                W.ClipBounds.Width * CurrentScale,
                W.ClipBounds.Height * CurrentScale);
            Builder.Append(",\"bounds\":{\"x\":").Append(UiColorUtilities.FormatFloat(ScaledBounds.X))
                   .Append(",\"y\":").Append(UiColorUtilities.FormatFloat(ScaledBounds.Y))
                   .Append(",\"width\":").Append(UiColorUtilities.FormatFloat(ScaledBounds.Width))
                   .Append(",\"height\":").Append(UiColorUtilities.FormatFloat(ScaledBounds.Height)).Append('}');
            Builder.Append(",\"clip\":{\"x\":").Append(UiColorUtilities.FormatFloat(ScaledClip.X))
                   .Append(",\"y\":").Append(UiColorUtilities.FormatFloat(ScaledClip.Y))
                   .Append(",\"width\":").Append(UiColorUtilities.FormatFloat(ScaledClip.Width))
                   .Append(",\"height\":").Append(UiColorUtilities.FormatFloat(ScaledClip.Height)).Append('}');
            Builder.Append(",\"visible\":").Append(VisibleNow ? "true" : "false");
            Builder.Append(",\"enabled\":").Append(W.Enabled ? "true" : "false");
            Builder.Append(",\"focusable\":").Append(W.Focusable ? "true" : "false");
            Builder.Append(",\"focused\":").Append(W.IsFocused ? "true" : "false");
            Builder.Append(",\"hovered\":").Append(W.IsHovered ? "true" : "false");
            Builder.Append(",\"selected\":").Append(W.DescribeSelected() ? "true" : "false");
            Builder.Append(",\"checked\":").Append(W.DescribeChecked() ? "true" : "false");
            Builder.Append(",\"expanded\":").Append(W.DescribeExpanded() ? "true" : "false");
            Builder.Append(",\"zOrder\":").Append(W.Slot.ZOrder);
            Builder.Append(",\"hitTarget\":").Append(HitOk ? "true" : "false");
            Builder.Append(",\"text\":").Append(string.IsNullOrEmpty(Text) ? "null" : JsonQuote(Text));
            Builder.Append(",\"value\":").Append(Value is null ? "null" : JsonQuote(Value));
            Builder.Append(",\"actions\":[");
            if (!string.IsNullOrEmpty(Action))
            {
                Builder.Append(JsonQuote(Action));
            }
            Builder.Append("],\"children\":[");
            for (var C = 0; C < W.Children.Count; C++)
            {
                if (C > 0)
                {
                    Builder.Append(',');
                }
                Builder.Append(JsonQuote(W.Children[C].AssignedSnapshotId));
            }
            Builder.Append("]}");
            NeedComma = true;
            W.AppendSemanticChildren(Builder, HostId, CurrentScale, ref NeedComma);
        }
    }

    private void UpdateHover(UiWidget? NextHover)
    {
        if (ReferenceEquals(HoveredWidget, NextHover))
        {
            return;
        }
        var PreviousHover = HoveredWidget;
        if (PreviousHover is not null)
        {
            PreviousHover.IsHovered = false;
        }
        HoveredWidget = NextHover;
        if (HoveredWidget is not null)
        {
            HoveredWidget.IsHovered = true;
        }
        if (PreviousHover is not null)
        {
            PreviousHover.OnHoverChanged(false);
        }
        if (HoveredWidget is not null)
        {
            HoveredWidget.OnHoverChanged(true);
        }
        MarkPaintDirty();
    }

    private static bool HasContextMenuAncestor(UiWidget? Leaf)
    {
        for (var Cursor = Leaf; Cursor is not null; Cursor = Cursor.Parent)
        {
            if (Cursor.Enabled && Cursor.Visible &&
                (Cursor.ContextMenuRequested is not null || Cursor.HasRightClickHandler))
            {
                return true;
            }
        }
        return false;
    }

    private bool TryHandleRightClickOrContextMenu(UiWidget? Leaf, float LogicalX, float LogicalY)
    {
        for (var Cursor = Leaf; Cursor is not null; Cursor = Cursor.Parent)
        {
            if (!Cursor.Enabled || !Cursor.Visible)
            {
                continue;
            }
            if (Cursor.OnRightClick(LogicalX, LogicalY))
            {
                MarkPaintDirty();
                return true;
            }
            var Items = Cursor.OnContextMenu(LogicalX, LogicalY);
            if (Items is not null && Items.Count > 0)
            {
                ShowContextMenu(LogicalX, LogicalY, Items);
                MarkLayoutDirty();
                return true;
            }
        }
        return false;
    }

    private void UpdateBehaviorHoverChain(UiWidget? RawTarget)
    {
        var NextSet = new HashSet<UiWidget>();
        for (var Cursor = RawTarget; Cursor is not null; Cursor = Cursor.Parent)
        {
            if (Cursor.Enabled && Cursor.Visible && Cursor.Behaviors.Count > 0)
            {
                NextSet.Add(Cursor);
            }
        }

        var Changed = false;
        if (BehaviorHoveredWidgets.Count > 0)
        {
            var ToRemove = new List<UiWidget>();
            foreach (var Previous in BehaviorHoveredWidgets)
            {
                if (!NextSet.Contains(Previous))
                {
                    ToRemove.Add(Previous);
                }
            }
            for (var Index = 0; Index < ToRemove.Count; Index++)
            {
                var Widget = ToRemove[Index];
                BehaviorHoveredWidgets.Remove(Widget);
                Widget.NotifyBehaviorHoverChanged(false);
                Changed = true;
            }
        }

        foreach (var Current in NextSet)
        {
            if (BehaviorHoveredWidgets.Add(Current))
            {
                Current.NotifyBehaviorHoverChanged(true);
                Changed = true;
            }
        }

        if (Changed)
        {
            MarkPaintDirty();
        }
    }

    private void NotifyActiveBehaviorPointerDown(UiWidget? RawTarget, float X, float Y, uint Button)
    {
        ActivePointerBehaviorWidgets.Clear();
        for (var Cursor = RawTarget; Cursor is not null; Cursor = Cursor.Parent)
        {
            if (Cursor.Enabled && Cursor.Visible && Cursor.Behaviors.Count > 0)
            {
                ActivePointerBehaviorWidgets.Add(Cursor);
                Cursor.NotifyBehaviorPointerDown(X, Y, Button);
            }
        }
    }

    private void ReleaseActiveBehaviorPointers(float X, float Y, uint Button)
    {
        if (ActivePointerBehaviorWidgets.Count == 0)
        {
            return;
        }
        for (var Index = 0; Index < ActivePointerBehaviorWidgets.Count; Index++)
        {
            ActivePointerBehaviorWidgets[Index].NotifyBehaviorPointerUp(X, Y, Button);
        }
        ActivePointerBehaviorWidgets.Clear();
    }

    private string ResolveElementId(UiWidget Widget)
    {
        if (string.IsNullOrEmpty(Widget.AssignedSnapshotId))
        {
            AssignSnapshotIds();
        }
        return Widget.AssignedSnapshotId;
    }

    private string[] BuildEventPath(UiWidget? Leaf)
    {
        var Items = new List<string>();
        for (var Cursor = Leaf; Cursor is not null; Cursor = Cursor.Parent)
        {
            Items.Add(ResolveElementId(Cursor));
        }
        return Items.ToArray();
    }

    private string BuildPointerFragment(UiWidget? Target, string[] EventPath, string? OverrideTargetId = null)
    {
        var TargetId = !string.IsNullOrEmpty(OverrideTargetId)
            ? OverrideTargetId
            : (Target is null ? null : ResolveElementId(Target));
        var CaptureId = ResolveEffectiveCaptureElementId();

        var Builder = new StringBuilder(256);
        Builder.Append("\"targetElementId\":").Append(TargetId is null ? "null" : JsonQuote(TargetId));
        Builder.Append(",\"eventPath\":[");
        for (var I = 0; I < EventPath.Length; I++)
        {
            if (I > 0)
            {
                Builder.Append(',');
            }
            Builder.Append(JsonQuote(EventPath[I]));
        }
        Builder.Append("],\"capture\":");
        if (CaptureId is null)
        {
            Builder.Append("null");
        }
        else
        {
            Builder.Append("{\"pointerId\":0,\"elementId\":").Append(JsonQuote(CaptureId)).Append('}');
        }
        return Builder.ToString();
    }

    private string BuildKeyFragment(string FocusBeforeId, string FocusAfterId, string[] EventPath)
    {
        var Builder = new StringBuilder(256);
        Builder.Append("\"targetElementId\":").Append(string.IsNullOrEmpty(FocusAfterId) ? "null" : JsonQuote(FocusAfterId));
        Builder.Append(",\"eventPath\":[");
        for (var I = 0; I < EventPath.Length; I++)
        {
            if (I > 0)
            {
                Builder.Append(',');
            }
            Builder.Append(JsonQuote(EventPath[I]));
        }
        Builder.Append("],\"focusBefore\":").Append(string.IsNullOrEmpty(FocusBeforeId) ? "null" : JsonQuote(FocusBeforeId));
        Builder.Append(",\"focusAfter\":").Append(string.IsNullOrEmpty(FocusAfterId) ? "null" : JsonQuote(FocusAfterId));
        return Builder.ToString();
    }

    private bool AdvanceFocusTab(bool Backwards)
    {
        var Candidates = FlatElements.Where(W => W.Focusable && W.Enabled && W.Visible).ToList();
        if (Candidates.Count == 0)
        {
            return false;
        }
        var Index = FocusedWidget is null ? -1 : Candidates.IndexOf(FocusedWidget);
        var NextIndex = Backwards
            ? (Index <= 0 ? Candidates.Count - 1 : Index - 1)
            : (Index + 1) % Candidates.Count;
        Focus(Candidates[NextIndex]);
        return true;
    }

    private static UiWidget? FindInteractiveAncestor(UiWidget? Leaf)
    {
        for (var Cursor = Leaf; Cursor is not null; Cursor = Cursor.Parent)
        {
            if (Cursor.Interactive && Cursor.Enabled && Cursor.Visible)
            {
                return Cursor;
            }
        }
        return null;
    }

    private static bool IsDescendantOrSelf(UiWidget Candidate, UiWidget Root)
    {
        for (var Cursor = (UiWidget?)Candidate; Cursor is not null; Cursor = Cursor.Parent)
        {
            if (ReferenceEquals(Cursor, Root))
            {
                return true;
            }
        }
        return false;
    }

    private static UiWidget? FindRecursive(UiWidget? Current, string Id)
    {
        if (Current is null)
        {
            return null;
        }
        if (string.Equals(Current.Id, Id, StringComparison.Ordinal))
        {
            return Current;
        }
        for (var I = 0; I < Current.Children.Count; I++)
        {
            var Found = FindRecursive(Current.Children[I], Id);
            if (Found is not null)
            {
                return Found;
            }
        }
        return null;
    }

    private static string JsonQuote(string Text)
    {
        return JsonSerializer.Serialize(Text);
    }

    internal bool IsButtonDoubleClick(
        ButtonWidget Button,
        float LogicalX,
        float LogicalY,
        double ThresholdMs,
        float DistanceTolerance)
    {
        if (LastClickedButtonTimestamp == 0)
        {
            return false;
        }
        var ElapsedMs = (Stopwatch.GetTimestamp() - LastClickedButtonTimestamp) * 1000.0 / Stopwatch.Frequency;
        if (ElapsedMs > ThresholdMs)
        {
            return false;
        }
        if (MathF.Abs(LogicalX - LastClickedButtonX) > DistanceTolerance ||
            MathF.Abs(LogicalY - LastClickedButtonY) > DistanceTolerance)
        {
            return false;
        }
        if (ReferenceEquals(LastClickedButton, Button))
        {
            return true;
        }
        if (!string.IsNullOrEmpty(LastClickedButtonAction) &&
            string.Equals(LastClickedButtonAction, Button.ActionName, StringComparison.Ordinal))
        {
            return true;
        }
        if (!string.IsNullOrEmpty(LastClickedButtonId) &&
            string.Equals(LastClickedButtonId, Button.Id, StringComparison.Ordinal))
        {
            return true;
        }
        return false;
    }

    internal void RecordButtonClick(ButtonWidget Button, float LogicalX, float LogicalY, long Timestamp)
    {
        LastClickedButton = Button;
        LastClickedButtonId = Button.Id ?? string.Empty;
        LastClickedButtonAction = Button.ActionName ?? string.Empty;
        LastClickedButtonTimestamp = Timestamp;
        LastClickedButtonX = LogicalX;
        LastClickedButtonY = LogicalY;
    }

    internal void ClearButtonClickRecord()
    {
        LastClickedButton = null;
        LastClickedButtonId = string.Empty;
        LastClickedButtonAction = string.Empty;
        LastClickedButtonTimestamp = 0;
    }

    internal bool DispatchExternalDragHover(UiDragPayload? Payload, float LocalX, float LocalY)
    {
        if (LastWidth > 0.0f && LastHeight > 0.0f && LayoutDirty)
        {
            CurrentScale = ComputeScale(LastWidth, LastHeight);
            PerformLayout(LastWidth / CurrentScale, LastHeight / CurrentScale);
            LayoutDirty = false;
            PaintDirty = true;
        }

        if (Payload is null)
        {
            var HadExternal = ExternalDragPayload is not null ||
                CurrentDropTargetWidget is not null ||
                CurrentDropTargetBehavior is not null;
            ClearExternalDragState();
            if (HadExternal)
            {
                MarkPaintDirty();
                FlushPendingLayoutAndPaint();
            }
            return false;
        }

        var Scale = MathF.Max(0.01f, CurrentScale);
        var Fx = LocalX / Scale;
        var Fy = LocalY / Scale;
        ExternalDragPayload = Payload;
        DragCursorX = Fx;
        DragCursorY = Fy;
        var RawTarget = RootValue?.HitTest(Fx, Fy);
        UpdateDragHoverTargetForPayload(RawTarget, Payload, Fx, Fy);
        MarkPaintDirty();
        FlushPendingLayoutAndPaint();
        return CurrentDropTargetCanAccept;
    }

    internal bool DispatchExternalDrop(UiDragPayload Payload, float LocalX, float LocalY)
    {
        ArgumentNullException.ThrowIfNull(Payload);
        if (LastWidth > 0.0f && LastHeight > 0.0f && LayoutDirty)
        {
            CurrentScale = ComputeScale(LastWidth, LastHeight);
            PerformLayout(LastWidth / CurrentScale, LastHeight / CurrentScale);
            LayoutDirty = false;
            PaintDirty = true;
        }

        var Scale = MathF.Max(0.01f, CurrentScale);
        var Fx = LocalX / Scale;
        var Fy = LocalY / Scale;
        ExternalDragPayload = Payload;
        DragCursorX = Fx;
        DragCursorY = Fy;
        var RawTarget = RootValue?.HitTest(Fx, Fy);
        UpdateDragHoverTargetForPayload(RawTarget, Payload, Fx, Fy);

        var Accepted = false;
        if (CurrentDropTargetCanAccept)
        {
            var DirectWidgetDrop = CurrentDropTargetWidget as IUiDropTarget;
            var DirectBehDrop = CurrentDropTargetBehavior as IUiDropTarget;
            if (DirectWidgetDrop is not null)
            {
                Accepted = DirectWidgetDrop.OnDrop(Payload, Fx, Fy);
            }
            else if (DirectBehDrop is not null)
            {
                Accepted = DirectBehDrop.OnDrop(Payload, Fx, Fy);
            }
            else if (CurrentDropTargetBehavior is not null)
            {
                Accepted = CurrentDropTargetBehavior.DropInternal(Payload, Fx, Fy);
            }
        }

        ClearExternalDragState();
        MarkPaintDirty();
        FlushPendingLayoutAndPaint();
        return Accepted;
    }

    internal void CompleteExternalDrag(bool Accepted)
    {
        var Payload = ActiveDragPayload;
        if (Payload is null)
        {
            return;
        }
        ClearCurrentDropTargetHover();
        var DirectSource = ActiveDragSourceWidget as IUiDragSource;
        var BehSource = ActiveDragSourceBehavior as IUiDragSource;
        if (DirectSource is not null)
        {
            DirectSource.OnDragCompleted(Payload, Accepted);
        }
        else if (BehSource is not null)
        {
            BehSource.OnDragCompleted(Payload, Accepted);
        }
        else if (ActiveDragSourceBehavior is not null)
        {
            ActiveDragSourceBehavior.DragCompletedInternal(Payload, Accepted);
        }
        ClearDragState();
        MarkPaintDirty();
        FlushPendingLayoutAndPaint();
    }

    private void PaintActiveDragPreview(UiCanvasDrawList DrawList, UiRect LogicalBounds)
    {
        var PreviewPayload = ActiveDragPayload ?? ExternalDragPayload;
        if (PreviewPayload is null)
        {
            return;
        }
        if (ActiveDragPayload is not null && !LogicalBounds.Contains(DragCursorX, DragCursorY))
        {
            return;
        }
        var HasAcceptingDrop = (CurrentDropTargetWidget is not null || CurrentDropTargetBehavior is not null) &&
            CurrentDropTargetCanAccept;
        PaintDragPill(DrawList, LogicalBounds, PreviewPayload, DragCursorX, DragCursorY, HasAcceptingDrop);
    }

    private void PaintEmbeddedDragPreviews(UiCanvasDrawList DrawList, UiRect LogicalBounds)
    {
        if (MountedEmbeddedHosts.Count == 0)
        {
            return;
        }
        UiEmbeddedHostWidget? ActiveSource = null;
        UiEmbeddedHostWidget? ExternalTarget = null;
        var AnyAcceptingTarget = false;
        foreach (var Embedded in MountedEmbeddedHosts)
        {
            var Child = Embedded.ChildHost;
            if ((Child.CurrentDropTargetWidget is not null || Child.CurrentDropTargetBehavior is not null) &&
                Child.CurrentDropTargetCanAccept)
            {
                AnyAcceptingTarget = true;
            }
            if (ActiveSource is null && Child.ActiveDragPayload is not null)
            {
                ActiveSource = Embedded;
            }
            if (ExternalTarget is null && Child.ExternalDragPayload is not null)
            {
                ExternalTarget = Embedded;
            }
        }
        if (ActiveSource is not null)
        {
            var Child = ActiveSource.ChildHost;
            var ChildScale = MathF.Max(0.01f, Child.EffectiveScale);
            var RootCursorX = ActiveSource.ArrangedBounds.X + Child.DragCursorX * ChildScale;
            var RootCursorY = ActiveSource.ArrangedBounds.Y + Child.DragCursorY * ChildScale;
            PaintDragPill(
                DrawList,
                LogicalBounds,
                Child.ActiveDragPayload!,
                RootCursorX,
                RootCursorY,
                AnyAcceptingTarget);
            return;
        }
        if (ExternalTarget is not null)
        {
            var Child = ExternalTarget.ChildHost;
            var ChildScale = MathF.Max(0.01f, Child.EffectiveScale);
            var RootCursorX = ExternalTarget.ArrangedBounds.X + Child.DragCursorX * ChildScale;
            var RootCursorY = ExternalTarget.ArrangedBounds.Y + Child.DragCursorY * ChildScale;
            PaintDragPill(
                DrawList,
                LogicalBounds,
                Child.ExternalDragPayload!,
                RootCursorX,
                RootCursorY,
                AnyAcceptingTarget);
        }
    }

    private void PaintDragPill(
        UiCanvasDrawList DrawList,
        UiRect LogicalBounds,
        UiDragPayload PreviewPayload,
        float CursorX,
        float CursorY,
        bool HasAcceptingDrop)
    {
        var Label = string.IsNullOrWhiteSpace(PreviewPayload.Label) ? PreviewPayload.Kind : PreviewPayload.Label;
        var TextSize = UiFontEngine.Shared.MeasureText(Label, UiFontRole.Bold, 13.0f);
        var BoxW = MathF.Max(88.0f, TextSize.Width + 24.0f);
        var BoxH = MathF.Max(30.0f, TextSize.Height + 14.0f);
        var X = Math.Clamp(CursorX + 12.0f, 4.0f, MathF.Max(4.0f, LogicalBounds.Width - BoxW - 4.0f));
        var Y = Math.Clamp(CursorY + 12.0f, 4.0f, MathF.Max(4.0f, LogicalBounds.Height - BoxH - 4.0f));
        var Rect = new UiRect(X, Y, BoxW, BoxH);
        var Radius = UiCornerRadius.All(6.0f);
        var FallbackColors = UiThemeTokens.DefaultDark.Colors;
        var Accent = PreviewPayload.AccentColor ?? ThemeValue.ResolveColor("accent.primary", FallbackColors["accent.primary"]);
        var SuccessColor = ThemeValue.ResolveColor("success", FallbackColors["success"]);
        var BorderColor = HasAcceptingDrop ? SuccessColor : Accent;
        var SurfaceColor = ThemeValue.ResolveColor("bg.elevated", FallbackColors["bg.elevated"]).MultiplyAlpha(0.94f);
        var ShadowColor = ThemeValue.ResolveColor("shadow.card", new UiColor(0, 0, 0, 140));
        var TextColor = ThemeValue.ResolveColor("text.primary", FallbackColors["text.primary"]);
        DrawList.AddShadow(Rect, Radius, new UiShadowSpec(0.0f, 4.0f, 10.0f, ShadowColor));
        DrawList.AddRoundedRectFilled(Rect, SurfaceColor, Radius);
        DrawList.AddRoundedRectBorder(Rect, new UiBorderSpec(1.5f, BorderColor), Radius);
        DrawList.AddText(
            Rect,
            Label,
            UiFontRole.Bold,
            13.0f,
            TextColor,
            UiTextAlignment.Center,
            UiVerticalAlignment.Center,
            UiTextOverflow.Ellipsis);
    }

    private static bool TryFindDragSource(
        UiWidget? Leaf,
        out UiWidget? SourceWidget,
        out UiBehaviorBase? SourceBehavior)
    {
        for (var Cursor = Leaf; Cursor is not null; Cursor = Cursor.Parent)
        {
            if (!Cursor.Enabled || !Cursor.Visible)
            {
                continue;
            }
            if (Cursor is IUiDragSource)
            {
                SourceWidget = Cursor;
                SourceBehavior = null;
                return true;
            }
            for (var Index = 0; Index < Cursor.Behaviors.Count; Index++)
            {
                var Beh = Cursor.Behaviors[Index];
                if (Beh.IsDragSource)
                {
                    SourceWidget = null;
                    SourceBehavior = Beh;
                    return true;
                }
            }
        }
        SourceWidget = null;
        SourceBehavior = null;
        return false;
    }

    private static UiDragPayload? TryInvokeBeginDrag(
        UiWidget? SourceWidget,
        UiBehaviorBase? SourceBehavior,
        float X,
        float Y)
    {
        if (SourceWidget is IUiDragSource DirectSource)
        {
            return DirectSource.TryBeginDrag(X, Y);
        }
        if (SourceBehavior is IUiDragSource BehaviorDirectSource)
        {
            return BehaviorDirectSource.TryBeginDrag(X, Y);
        }
        if (SourceBehavior is not null)
        {
            return SourceBehavior.TryBeginDragInternal(X, Y);
        }
        return null;
    }

    private void UpdateDragHoverTarget(UiWidget? RawTarget, float LogicalX, float LogicalY)
    {
        if (ActiveDragPayload is null)
        {
            return;
        }
        UpdateDragHoverTargetForPayload(RawTarget, ActiveDragPayload, LogicalX, LogicalY);
    }

    private void UpdateDragHoverTargetForPayload(
        UiWidget? RawTarget,
        UiDragPayload Payload,
        float LogicalX,
        float LogicalY)
    {
        UiWidget? NextWidget = null;
        UiBehaviorBase? NextBehavior = null;
        var CanAccept = false;

        for (var Cursor = RawTarget; Cursor is not null; Cursor = Cursor.Parent)
        {
            if (!Cursor.Enabled || !Cursor.Visible)
            {
                continue;
            }
            var DirectDrop = Cursor as IUiDropTarget;
            if (DirectDrop is not null)
            {
                NextWidget = Cursor;
                CanAccept = Cursor.CanAcceptDropAt(Payload, LogicalX, LogicalY);
                break;
            }
            for (var Index = 0; Index < Cursor.Behaviors.Count; Index++)
            {
                var Beh = Cursor.Behaviors[Index];
                var DirectBehDrop = Beh as IUiDropTarget;
                if (DirectBehDrop is not null)
                {
                    NextBehavior = Beh;
                    CanAccept = DirectBehDrop.CanAcceptDrop(Payload);
                    break;
                }
                if (Beh.IsDropTarget)
                {
                    NextBehavior = Beh;
                    CanAccept = Beh.CanAcceptDropInternal(Payload);
                    break;
                }
            }
            if (NextBehavior is not null)
            {
                break;
            }
        }

        if (!ReferenceEquals(CurrentDropTargetWidget, NextWidget) ||
            !ReferenceEquals(CurrentDropTargetBehavior, NextBehavior))
        {
            ClearCurrentDropTargetHover();

            CurrentDropTargetWidget = NextWidget;
            CurrentDropTargetBehavior = NextBehavior;
            CurrentDropTargetCanAccept = CanAccept;

            var NewWidgetDrop = CurrentDropTargetWidget as IUiDropTarget;
            if (NewWidgetDrop is not null)
            {
                NewWidgetDrop.OnDragHoverChanged(Payload, CanAccept);
            }
            CurrentDropTargetWidget?.OnDragHoverMove(Payload, LogicalX, LogicalY, CanAccept);
            var NewBehDrop = CurrentDropTargetBehavior as IUiDropTarget;
            if (NewBehDrop is not null)
            {
                NewBehDrop.OnDragHoverChanged(Payload, CanAccept);
            }
            else if (CurrentDropTargetBehavior is not null)
            {
                CurrentDropTargetBehavior.DragHoverChangedInternal(Payload, CanAccept);
            }
        }
        else
        {
            CurrentDropTargetCanAccept = CanAccept;
            CurrentDropTargetWidget?.OnDragHoverMove(Payload, LogicalX, LogicalY, CanAccept);
        }
    }

    private void ClearCurrentDropTargetHover()
    {
        var OldWidgetDrop = CurrentDropTargetWidget as IUiDropTarget;
        if (OldWidgetDrop is not null)
        {
            OldWidgetDrop.OnDragHoverChanged(null, false);
        }
        CurrentDropTargetWidget?.OnDragHoverMove(null, 0.0f, 0.0f, false);
        var OldBehDrop = CurrentDropTargetBehavior as IUiDropTarget;
        if (OldBehDrop is not null)
        {
            OldBehDrop.OnDragHoverChanged(null, false);
        }
        else if (CurrentDropTargetBehavior is not null)
        {
            CurrentDropTargetBehavior.DragHoverChangedInternal(null, false);
        }
        CurrentDropTargetWidget = null;
        CurrentDropTargetBehavior = null;
        CurrentDropTargetCanAccept = false;
    }

    private void ClearExternalDragState()
    {
        if (ActiveDragPayload is null)
        {
            ClearCurrentDropTargetHover();
        }
        ExternalDragPayload = null;
    }

    private void CompleteActiveDrag(float X, float Y)
    {
        var Payload = ActiveDragPayload;
        if (Payload is null)
        {
            return;
        }
        var Accepted = false;
        if (CurrentDropTargetCanAccept)
        {
            if (CurrentDropTargetWidget is IUiDropTarget DirectWidgetDrop)
            {
                Accepted = DirectWidgetDrop.OnDrop(Payload, X, Y);
            }
            else if (CurrentDropTargetBehavior is IUiDropTarget DirectBehDrop)
            {
                Accepted = DirectBehDrop.OnDrop(Payload, X, Y);
            }
            else if (CurrentDropTargetBehavior is not null)
            {
                Accepted = CurrentDropTargetBehavior.DropInternal(Payload, X, Y);
            }
        }

        if (CurrentDropTargetWidget is IUiDropTarget EndWidgetDrop)
        {
            EndWidgetDrop.OnDragHoverChanged(null, false);
        }
        CurrentDropTargetWidget?.OnDragHoverMove(null, 0.0f, 0.0f, false);
        if (CurrentDropTargetBehavior is IUiDropTarget EndBehDrop)
        {
            EndBehDrop.OnDragHoverChanged(null, false);
        }
        else if (CurrentDropTargetBehavior is not null)
        {
            CurrentDropTargetBehavior.DragHoverChangedInternal(null, false);
        }

        if (ActiveDragSourceWidget is IUiDragSource DirectSource)
        {
            DirectSource.OnDragCompleted(Payload, Accepted);
        }
        else if (ActiveDragSourceBehavior is IUiDragSource BehSource)
        {
            BehSource.OnDragCompleted(Payload, Accepted);
        }
        else if (ActiveDragSourceBehavior is not null)
        {
            ActiveDragSourceBehavior.DragCompletedInternal(Payload, Accepted);
        }

        ClearDragState();
    }

    internal void CancelActiveDrag()
    {
        if (ActiveDragPayload is null)
        {
            DragCandidateWidget = null;
            DragCandidateBehavior = null;
            return;
        }
        var Payload = ActiveDragPayload;
        if (CurrentDropTargetWidget is IUiDropTarget EndWidgetDrop)
        {
            EndWidgetDrop.OnDragHoverChanged(null, false);
        }
        CurrentDropTargetWidget?.OnDragHoverMove(null, 0.0f, 0.0f, false);
        if (CurrentDropTargetBehavior is IUiDropTarget EndBehDrop)
        {
            EndBehDrop.OnDragHoverChanged(null, false);
        }
        else if (CurrentDropTargetBehavior is not null)
        {
            CurrentDropTargetBehavior.DragHoverChangedInternal(null, false);
        }

        if (ActiveDragSourceWidget is IUiDragSource DirectSource)
        {
            DirectSource.OnDragCompleted(Payload, false);
        }
        else if (ActiveDragSourceBehavior is IUiDragSource BehSource)
        {
            BehSource.OnDragCompleted(Payload, false);
        }
        else if (ActiveDragSourceBehavior is not null)
        {
            ActiveDragSourceBehavior.DragCompletedInternal(Payload, false);
        }

        ClearDragState();
        MarkPaintDirty();
    }

    private void ClearDragState()
    {
        DragCandidateWidget = null;
        DragCandidateBehavior = null;
        ActiveDragPayload = null;
        ActiveDragSourceWidget = null;
        ActiveDragSourceBehavior = null;
        CurrentDropTargetWidget = null;
        CurrentDropTargetBehavior = null;
        CurrentDropTargetCanAccept = false;
    }
}
