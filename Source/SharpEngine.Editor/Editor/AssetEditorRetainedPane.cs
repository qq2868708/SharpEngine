using System.Globalization;
using SharpEngine.Interop;
using SharpEngine.UI;

namespace SharpEngine.Editor;

internal sealed class AssetEditorRetainedPaneSet : IDisposable
{
    private sealed class PaneEntry
    {
        public PaneEntry(
            string PaneId,
            string SlotId,
            string ElementId,
            UiHost Host,
            Func<string> SignatureProvider,
            Action<UiHost> RebuildRoot,
            float FallbackWidth,
            float FallbackHeight)
        {
            this.PaneId = PaneId;
            this.SlotId = SlotId;
            this.ElementId = ElementId;
            this.Host = Host;
            this.SignatureProvider = SignatureProvider;
            this.RebuildRoot = RebuildRoot;
            this.FallbackWidth = FallbackWidth;
            this.FallbackHeight = FallbackHeight;
            ViewportMarkup = "<div class=\"viewport3d\"><viewport id=\"" +
                AssetEditorInstanceUtilities.EscapeAttribute(ElementId) +
                "\" data-native-ui-canvas=\"" +
                AssetEditorInstanceUtilities.EscapeAttribute(SlotId) +
                "\" tabindex=\"0\" /></div>";
        }

        public string ViewportMarkup
        {
            get;
        }

        public string PaneId
        {
            get;
        }

        public string SlotId
        {
            get;
        }

        public string ElementId
        {
            get;
        }

        public UiHost Host
        {
            get;
        }

        public Func<string> SignatureProvider
        {
            get;
        }

        public Action<UiHost> RebuildRoot
        {
            get;
        }

        public float FallbackWidth
        {
            get;
        }

        public float FallbackHeight
        {
            get;
        }

        public string LastSignature = string.Empty;
        public bool HasSyncedOnce;
        public bool WasVisible;
        public string LastHostId = string.Empty;
        public bool HasPendingScroll;
        public float PendingScrollX;
        public float PendingScrollY;
        public bool HasPendingTreeScroll;
        public float PendingTreeScrollOffset;
    }

    private readonly EditorAssetOpenContext Context;
    private readonly string Prefix;
    private readonly Action? OnAfterInput;
    private readonly Dictionary<string, PaneEntry> PanesById = new(StringComparer.Ordinal);
    private readonly List<PaneEntry> OrderedPanes = new();
    private bool FlushingInput;
    private bool Disposed;

    public AssetEditorRetainedPaneSet(
        EditorAssetOpenContext Context,
        string Prefix,
        Action? OnAfterInput = null)
    {
        ArgumentNullException.ThrowIfNull(Context);
        ArgumentException.ThrowIfNullOrWhiteSpace(Prefix);
        this.Context = Context;
        this.Prefix = Prefix;
        this.OnAfterInput = OnAfterInput;
    }

    public UiHost RegisterPane(
        string PaneId,
        Func<string> SignatureProvider,
        Action<UiHost> RebuildRoot,
        float FallbackWidth = 360.0f,
        float FallbackHeight = 520.0f)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(PaneId);
        ArgumentNullException.ThrowIfNull(SignatureProvider);
        ArgumentNullException.ThrowIfNull(RebuildRoot);
        if (Disposed)
        {
            throw new ObjectDisposedException(nameof(AssetEditorRetainedPaneSet));
        }
        if (PanesById.ContainsKey(PaneId))
        {
            throw new InvalidOperationException($"Retained pane '{PaneId}' is already registered.");
        }

        var SlotId = $"{Prefix}:{Context.EditorRootId}:{PaneId}";
        var ElementId = $"{Prefix}Canvas-{PaneId}";
        var Host = new UiHost(Context.EditorRootId, SlotId);
        Host.EmbeddedOnly = NativeUiBridge.HasWindowShellApi;
        Host.TexturePathResolver = UriOrPath =>
            UiEditorHostBridge.ResolveTexturePath(Context.Runtime.Assets, UriOrPath);
        Context.Runtime.NativeCanvases.Register(
            SlotId,
            Host,
            AfterInputFlush: HandleAfterInputFlush);

        var Entry = new PaneEntry(
            PaneId,
            SlotId,
            ElementId,
            Host,
            SignatureProvider,
            RebuildRoot,
            FallbackWidth,
            FallbackHeight);
        PanesById.Add(PaneId, Entry);
        OrderedPanes.Add(Entry);
        return Host;
    }

    public string BuildViewportMarkup(string PaneId)
    {
        PaneEntry? Entry;
        if (!PanesById.TryGetValue(PaneId, out Entry) || Entry is null)
        {
            return string.Empty;
        }
        if (!Entry.HasSyncedOnce)
        {
            SyncEntry(Entry, Force: true);
        }
        return Entry.ViewportMarkup;
    }

    public void SyncPane(string PaneId, bool Force = false)
    {
        if (Disposed)
        {
            return;
        }
        PaneEntry? Entry;
        if (PanesById.TryGetValue(PaneId, out Entry) && Entry is not null)
        {
            SyncEntry(Entry, Force);
        }
    }

    public void SyncAll(bool Force = false)
    {
        if (Disposed)
        {
            return;
        }
        for (var Index = 0; Index < OrderedPanes.Count; Index++)
        {
            SyncEntry(OrderedPanes[Index], Force);
        }
    }

    public void UpdateAll(float DeltaSeconds)
    {
        if (Disposed)
        {
            return;
        }
        for (var Index = 0; Index < OrderedPanes.Count; Index++)
        {
            var Entry = OrderedPanes[Index];
            SyncEntry(Entry, Force: false);
            UpdateEntry(Entry, DeltaSeconds);
        }
    }

    public UiHost? GetHost(string PaneId)
    {
        if (Disposed)
        {
            return null;
        }
        PaneEntry? Entry;
        if (!PanesById.TryGetValue(PaneId, out Entry) || Entry is null)
        {
            return null;
        }
        if (!Entry.HasSyncedOnce)
        {
            SyncEntry(Entry, Force: true);
        }
        return Entry.Host;
    }

    public void Dispose()
    {
        if (Disposed)
        {
            return;
        }
        Disposed = true;
        for (var Index = 0; Index < OrderedPanes.Count; Index++)
        {
            var Entry = OrderedPanes[Index];
            if (!NativeUiBridge.HasWindowShellApi && Entry.Host.EmbeddingParent is null)
            {
                Entry.Host.ClearNativeSubmission();
            }
            Context.Runtime.NativeCanvases.Unregister(Entry.SlotId);
        }
        PanesById.Clear();
        OrderedPanes.Clear();
    }

    private void HandleAfterInputFlush()
    {
        if (Disposed || FlushingInput)
        {
            return;
        }
        FlushingInput = true;
        try
        {
            OnAfterInput?.Invoke();
            SyncAll(Force: false);
            UpdateAll(0.0f);
            Context.FlushRetainedPaneInput();
        }
        finally
        {
            FlushingInput = false;
        }
    }

    private static void SyncEntry(PaneEntry Entry, bool Force)
    {
        var Signature = Entry.SignatureProvider();
        if (!Force && Entry.HasSyncedOnce && string.Equals(Signature, Entry.LastSignature, StringComparison.Ordinal))
        {
            return;
        }

        var PreviousFocusedId = Entry.Host.Focused?.Id;

        var PreviousScroll = FindFirstDescendant<ScrollViewWidget>(Entry.Host.Root);
        var PreviousScrollId = PreviousScroll?.Id ?? string.Empty;
        var SavedScrollX = PreviousScroll?.ScrollX ?? 0.0f;
        var SavedScrollY = PreviousScroll?.ScrollY ?? 0.0f;

        var PreviousTree = FindFirstDescendant<TreeViewWidget>(Entry.Host.Root);
        var PreviousTreeId = PreviousTree?.Id ?? string.Empty;
        var SavedTreeScroll = PreviousTree?.ScrollOffset ?? 0.0f;

        Entry.RebuildRoot(Entry.Host);
        Entry.LastSignature = Signature;
        Entry.HasSyncedOnce = true;

        if (!string.IsNullOrEmpty(PreviousFocusedId))
        {
            var NextFocused = Entry.Host.FindById(PreviousFocusedId);
            if (NextFocused is not null && NextFocused.Focusable && NextFocused.Enabled && NextFocused.Visible)
            {
                Entry.Host.Focus(NextFocused);
            }
        }

        var NextScroll = FindFirstDescendant<ScrollViewWidget>(Entry.Host.Root);
        if (PreviousScroll is not null &&
            NextScroll is not null &&
            !string.IsNullOrEmpty(PreviousScrollId) &&
            string.Equals(NextScroll.Id, PreviousScrollId, StringComparison.Ordinal) &&
            (SavedScrollX > 0.0f || SavedScrollY > 0.0f))
        {
            Entry.PendingScrollX = SavedScrollX;
            Entry.PendingScrollY = SavedScrollY;
            Entry.HasPendingScroll = true;
        }
        else
        {
            Entry.HasPendingScroll = false;
        }

        var NextTree = FindFirstDescendant<TreeViewWidget>(Entry.Host.Root);
        if (PreviousTree is not null &&
            NextTree is not null &&
            !string.IsNullOrEmpty(PreviousTreeId) &&
            string.Equals(NextTree.Id, PreviousTreeId, StringComparison.Ordinal) &&
            SavedTreeScroll > 0.0f)
        {
            Entry.PendingTreeScrollOffset = SavedTreeScroll;
            Entry.HasPendingTreeScroll = true;
        }
        else
        {
            Entry.HasPendingTreeScroll = false;
        }
    }

    private void UpdateEntry(PaneEntry Entry, float DeltaSeconds)
    {
        string? OwningHostId;
        UiRect Bounds;
        var HasRect = Context.TryGetElementHostAndRect(Entry.ElementId, out OwningHostId, out Bounds);
        if (HasRect && !string.IsNullOrWhiteSpace(OwningHostId) && Bounds.Width > 1.0f && Bounds.Height > 1.0f)
        {
            var HostChanged = !string.Equals(Entry.LastHostId, OwningHostId, StringComparison.Ordinal);
            if (HostChanged)
            {
                Entry.Host.HostId = OwningHostId;
                Entry.LastHostId = OwningHostId;
            }
            Entry.WasVisible = true;
            Entry.Host.Update(DeltaSeconds, Bounds.Width, Bounds.Height);
            ApplyPendingScrollIfNeeded(Entry, Bounds.Width, Bounds.Height);
            return;
        }

        if (Entry.Host.EmbeddingParent is not null)
        {
            var EmbeddedBounds = Entry.Host.EmbeddedBoundsInParent;
            if (EmbeddedBounds.Width > 1.0f && EmbeddedBounds.Height > 1.0f)
            {
                var ParentHostId = Entry.Host.EmbeddingParent.HostId;
                if (!string.IsNullOrWhiteSpace(ParentHostId) &&
                    !string.Equals(Entry.LastHostId, ParentHostId, StringComparison.Ordinal))
                {
                    Entry.Host.HostId = ParentHostId;
                    Entry.LastHostId = ParentHostId;
                }
                Entry.WasVisible = true;
                Entry.Host.Update(DeltaSeconds, EmbeddedBounds.Width, EmbeddedBounds.Height);
                ApplyPendingScrollIfNeeded(Entry, EmbeddedBounds.Width, EmbeddedBounds.Height);
            }
            return;
        }

        if (!Context.Runtime.HasLiveUi)
        {
            if (!string.Equals(Entry.LastHostId, Context.EditorRootId, StringComparison.Ordinal))
            {
                Entry.Host.HostId = Context.EditorRootId;
                Entry.LastHostId = Context.EditorRootId;
            }
            Entry.WasVisible = true;
            Entry.Host.Update(DeltaSeconds, Entry.FallbackWidth, Entry.FallbackHeight);
            ApplyPendingScrollIfNeeded(Entry, Entry.FallbackWidth, Entry.FallbackHeight);
            return;
        }

        if (Entry.WasVisible)
        {
            if (!NativeUiBridge.HasWindowShellApi)
            {
                Entry.Host.ClearNativeSubmission();
            }
            Entry.WasVisible = false;
            Entry.LastHostId = string.Empty;
        }
    }

    private static void ApplyPendingScrollIfNeeded(PaneEntry Entry, float Width, float Height)
    {
        var Applied = false;
        if (Entry.HasPendingScroll)
        {
            Entry.HasPendingScroll = false;
            var Scroll = FindFirstDescendant<ScrollViewWidget>(Entry.Host.Root);
            if (Scroll is not null)
            {
                Scroll.ScrollX = Entry.PendingScrollX;
                Scroll.ScrollY = Entry.PendingScrollY;
                Applied = true;
            }
        }
        if (Entry.HasPendingTreeScroll)
        {
            Entry.HasPendingTreeScroll = false;
            var Tree = FindFirstDescendant<TreeViewWidget>(Entry.Host.Root);
            if (Tree is not null)
            {
                Tree.ScrollOffset = Entry.PendingTreeScrollOffset;
                Applied = true;
            }
        }
        if (Applied)
        {
            Entry.Host.Update(0.0f, Width, Height);
        }
    }

    private static TWidget? FindFirstDescendant<TWidget>(UiWidget? Root) where TWidget : UiWidget
    {
        if (Root is null)
        {
            return null;
        }
        var DirectMatch = Root as TWidget;
        if (DirectMatch is not null)
        {
            return DirectMatch;
        }
        for (var Index = 0; Index < Root.Children.Count; Index++)
        {
            var ChildMatch = FindFirstDescendant<TWidget>(Root.Children[Index]);
            if (ChildMatch is not null)
            {
                return ChildMatch;
            }
        }
        return null;
    }
}

internal static class AssetEditorRetainedUi
{
    public static readonly UiColor SurfaceColor = new UiColor(34, 38, 46, 255);
    public static readonly UiColor SurfaceElevatedColor = new UiColor(40, 45, 55, 255);
    public static readonly UiColor RecessedWellColor = new UiColor(27, 31, 38, 255);
    public static readonly UiColor ZebraRowColor = new UiColor(31, 36, 44, 255);
    public static readonly UiColor InputBackgroundColor = new UiColor(24, 28, 34, 255);
    public static readonly UiColor DisabledInputBackgroundColor = new UiColor(30, 34, 42, 255);
    public static readonly UiColor BorderColor = new UiColor(45, 52, 64, 255);
    public static readonly UiColor InputBorderColor = new UiColor(54, 62, 74, 255);
    public static readonly UiColor TextPrimaryColor = new UiColor(230, 237, 243, 255);
    public static readonly UiColor TextSecondaryColor = new UiColor(178, 190, 206, 255);
    public static readonly UiColor TextMutedColor = new UiColor(139, 148, 158, 255);
    public static readonly UiColor AccentColor = new UiColor(56, 139, 253, 255);
    public static readonly UiColor AccentMutedColor = new UiColor(46, 90, 136, 255);
    public static readonly UiColor DangerColor = new UiColor(217, 83, 79, 255);
    public static readonly UiColor WarningColor = new UiColor(210, 153, 34, 255);
    public static readonly UiColor SuccessColor = new UiColor(63, 185, 80, 255);

    private static readonly UiColor AxisRedColor = new UiColor(224, 90, 90, 255);
    private static readonly UiColor AxisGreenColor = new UiColor(90, 196, 110, 255);
    private static readonly UiColor AxisBlueColor = new UiColor(90, 155, 224, 255);
    private static readonly UiColor AxisAlphaColor = new UiColor(212, 164, 85, 255);

    private static readonly UiInteractiveStyle EditableInputStyle = new()
    {
        StyleId = "asset-editor.input",
        TargetKind = "TextInput",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(InputBackgroundColor),
            BorderColor = InputBorderColor,
            TextColor = TextPrimaryColor,
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(28, 33, 41, 255)),
            BorderColor = new UiColor(78, 92, 112, 255),
            TextColor = TextPrimaryColor,
        },
        Focused = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(22, 26, 33, 255)),
            BorderColor = AccentColor,
            TextColor = TextPrimaryColor,
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(DisabledInputBackgroundColor),
            BorderColor = BorderColor,
            TextColor = TextSecondaryColor,
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontSize = 11.5f,
        Padding = UiThickness.Symmetric(6.0f, 3.0f),
        TransitionSeconds = 0.05f,
    };

    private static readonly UiInteractiveStyle CompactVectorInputStyle = new()
    {
        StyleId = "asset-editor.vector-input",
        TargetKind = "TextInput",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(InputBackgroundColor),
            BorderColor = InputBorderColor,
            TextColor = TextPrimaryColor,
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(28, 33, 41, 255)),
            BorderColor = new UiColor(78, 92, 112, 255),
            TextColor = TextPrimaryColor,
        },
        Focused = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(22, 26, 33, 255)),
            BorderColor = AccentColor,
            TextColor = TextPrimaryColor,
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(DisabledInputBackgroundColor),
            BorderColor = BorderColor,
            TextColor = TextSecondaryColor,
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontSize = 11.0f,
        Padding = UiThickness.Symmetric(4.0f, 2.0f),
        TransitionSeconds = 0.05f,
    };

    public static readonly UiInteractiveStyle SelectControlStyle = new()
    {
        StyleId = "asset-editor.select",
        TargetKind = "Select",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(InputBackgroundColor),
            BorderColor = InputBorderColor,
            TextColor = TextPrimaryColor,
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(29, 34, 42, 255)),
            BorderColor = new UiColor(78, 92, 112, 255),
            TextColor = TextPrimaryColor,
        },
        Focused = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(24, 29, 36, 255)),
            BorderColor = AccentColor,
            TextColor = TextPrimaryColor,
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(DisabledInputBackgroundColor),
            BorderColor = BorderColor,
            TextColor = TextSecondaryColor,
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontSize = 11.5f,
        Padding = UiThickness.Symmetric(6.0f, 3.0f),
        TransitionSeconds = 0.05f,
        Parts = new Dictionary<string, UiPartStyle>(StringComparer.Ordinal)
        {
            ["dropdown"] = new UiPartStyle(
                Background: UiBrush.Solid(SurfaceElevatedColor),
                BorderColor: AccentColor,
                CornerRadius: 4.0f,
                BorderThickness: 1.0f),
            ["arrow"] = new UiPartStyle(
                TextColor: TextSecondaryColor),
        },
    };

    private static readonly UiInteractiveStyle CheckBoxControlStyle = new()
    {
        StyleId = "asset-editor.checkbox",
        TargetKind = "CheckBox",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(InputBackgroundColor),
            BorderColor = InputBorderColor,
            TextColor = TextPrimaryColor,
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(31, 37, 46, 255)),
            BorderColor = AccentColor,
            TextColor = TextPrimaryColor,
        },
        Checked = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AccentMutedColor),
            BorderColor = AccentColor,
            TextColor = TextPrimaryColor,
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(DisabledInputBackgroundColor),
            BorderColor = BorderColor,
            TextColor = TextMutedColor,
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontSize = 11.5f,
        Padding = UiThickness.All(2.0f),
        TransitionSeconds = 0.05f,
    };

    private static readonly UiInteractiveStyle NeutralButtonStyle = CreateButtonStyle(
        new UiColor(46, 52, 62, 255),
        new UiColor(64, 73, 86, 255),
        TextPrimaryColor,
        new UiColor(58, 66, 80, 255),
        new UiColor(92, 110, 134, 255),
        new UiColor(39, 46, 56, 255));

    private static readonly UiInteractiveStyle AccentButtonStyle = CreateButtonStyle(
        AccentMutedColor,
        AccentColor,
        new UiColor(240, 246, 255, 255),
        new UiColor(55, 108, 162, 255),
        new UiColor(96, 165, 255, 255),
        new UiColor(36, 74, 112, 255));

    private static readonly UiInteractiveStyle SelectedButtonStyle = CreateButtonStyle(
        new UiColor(48, 86, 126, 255),
        AccentColor,
        new UiColor(242, 248, 255, 255),
        new UiColor(58, 104, 152, 255),
        new UiColor(102, 168, 255, 255),
        new UiColor(38, 70, 104, 255));

    private static readonly UiInteractiveStyle DangerButtonStyle = CreateButtonStyle(
        new UiColor(88, 38, 42, 255),
        DangerColor,
        new UiColor(255, 224, 226, 255),
        new UiColor(112, 46, 52, 255),
        new UiColor(235, 104, 100, 255),
        new UiColor(72, 30, 34, 255));

    public static readonly UiInteractiveStyle TreeViewStyle = new()
    {
        StyleId = "asset-editor.tree-view",
        TargetKind = "TreeView",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(RecessedWellColor),
            BorderColor = BorderColor,
            TextColor = TextPrimaryColor,
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(48, 56, 69, 255)),
            TextColor = new UiColor(242, 247, 255, 255),
        },
        Selected = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AccentMutedColor),
            BorderColor = AccentColor,
            TextColor = new UiColor(242, 248, 255, 255),
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontSize = 12.0f,
        Parts = new Dictionary<string, UiPartStyle>(StringComparer.Ordinal)
        {
            ["chevron"] = new UiPartStyle(TextColor: TextMutedColor, Size: 1.5f),
        },
    };

    public static (ScrollViewWidget Scroll, VerticalStackWidget Content) CreateScrollRoot(string Id)
    {
        var Scroll = new ScrollViewWidget
        {
            Id = Id ?? string.Empty,
            AllowVertical = true,
            AllowHorizontal = false,
            WheelStep = 40.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                ClipContent = true,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = RecessedWellColor,
            },
        };

        var Content = new VerticalStackWidget
        {
            Padding = UiThickness.All(10.0f),
            Gap = 8.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        Scroll.AddChild(Content);
        return (Scroll, Content);
    }

    public static (PanelWidget Card, VerticalStackWidget Body) CreateSectionCard(
        string Title,
        string? Badge = null,
        UiWidget? HeaderRight = null)
    {
        var Card = new PanelWidget
        {
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = SurfaceColor,
                BorderColor = BorderColor,
                BorderThickness = 1.0f,
                CornerRadius = 4.0f,
                Padding = new UiThickness(9.0f, 8.0f, 9.0f, 9.0f),
            },
        };

        var Wrapper = new VerticalStackWidget
        {
            Gap = 6.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        var Header = new HorizontalStackWidget
        {
            Gap = 6.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        Header.AddChild(new TextWidget
        {
            Text = Title ?? string.Empty,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(18.0f),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontRole = UiFontRole.Bold,
                FontSize = 11.5f,
                TextColor = TextPrimaryColor,
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Ellipsis,
            },
        });

        if (!string.IsNullOrEmpty(Badge))
        {
            Header.AddChild(new TextWidget
            {
                Text = Badge,
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Auto,
                    Height = UiAxisSize.Fixed(18.0f),
                    VerticalAlignment = UiAlignment.Center,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = SurfaceElevatedColor,
                    BorderColor = BorderColor,
                    BorderThickness = 1.0f,
                    CornerRadius = 3.0f,
                    Padding = UiThickness.Symmetric(6.0f, 1.0f),
                    FontSize = 10.5f,
                    TextColor = TextMutedColor,
                    VerticalAlignment = UiVerticalAlignment.Center,
                    TextAlignment = UiTextAlignment.Center,
                },
            });
        }

        if (HeaderRight is not null)
        {
            Header.AddChild(HeaderRight);
        }

        Wrapper.AddChild(Header);

        Wrapper.AddChild(new PanelWidget
        {
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(1.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = BorderColor,
            },
        });

        var Body = new VerticalStackWidget
        {
            Gap = 6.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        Wrapper.AddChild(Body);
        Card.AddChild(Wrapper);
        return (Card, Body);
    }

    public static UiWidget CreateReadOnlyFieldRow(string Label, string Value, string? InputId = null)
    {
        var Input = new TextInputWidget
        {
            Id = InputId ?? string.Empty,
            Value = Value ?? string.Empty,
            ReadOnly = true,
            Enabled = false,
            Focusable = false,
            ActionName = string.Empty,
            Style = EditableInputStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(24.0f),
            },
        };
        return CreateLabeledRow(Label, Input);
    }

    public static UiWidget CreateTextFieldRow(
        string Label,
        string Value,
        bool ReadOnly,
        Action<string> OnCommit,
        string? InputId = null,
        string? Placeholder = null,
        string? ActionName = null)
    {
        var Input = new TextInputWidget
        {
            Id = InputId ?? string.Empty,
            Value = Value ?? string.Empty,
            Placeholder = Placeholder ?? string.Empty,
            ReadOnly = ReadOnly,
            Enabled = !ReadOnly,
            Focusable = !ReadOnly,
            ActionName = ReadOnly ? string.Empty : (ActionName ?? string.Empty),
            KeepFocusOnSubmit = true,
            Style = EditableInputStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(24.0f),
            },
        };
        if (!ReadOnly)
        {
            Input.TextCommitted += Committed =>
            {
                OnCommit(Committed);
            };
        }
        return CreateLabeledRow(Label, Input);
    }

    public static UiWidget CreateVectorFieldRow(
        string Label,
        IReadOnlyList<(string AxisLabel, string InputId, string Value, Action<string> OnCommit, string? ActionName)> Axes,
        bool ReadOnly)
    {
        return CreateVectorFieldRowWithHeaderRight(Label, Axes, ReadOnly, null);
    }

    public static UiWidget CreateVectorFieldRowWithHeaderRight(
        string Label,
        IReadOnlyList<(string AxisLabel, string InputId, string Value, Action<string> OnCommit, string? ActionName)> Axes,
        bool ReadOnly,
        UiWidget? HeaderRight)
    {
        var Container = new VerticalStackWidget
        {
            Gap = 3.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        var Header = new HorizontalStackWidget
        {
            Gap = 6.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        Header.AddChild(new TextWidget
        {
            Text = Label ?? string.Empty,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(16.0f),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.0f,
                TextColor = TextSecondaryColor,
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Ellipsis,
            },
        });
        if (HeaderRight is not null)
        {
            Header.AddChild(HeaderRight);
        }
        Container.AddChild(Header);

        var AxisRow = new HorizontalStackWidget
        {
            Gap = 4.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(24.0f),
            },
        };

        for (var Index = 0; Index < Axes.Count; Index++)
        {
            var Axis = Axes[Index];
            var Cell = new HorizontalStackWidget
            {
                Gap = 0.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(1.0f),
                    Height = UiAxisSize.Fill(),
                },
            };

            Cell.AddChild(new TextWidget
            {
                Text = Axis.AxisLabel ?? string.Empty,
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(14.0f),
                    Height = UiAxisSize.Fill(),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = SurfaceElevatedColor,
                    BorderColor = InputBorderColor,
                    BorderThickness = 1.0f,
                    CornerRadius = 2.0f,
                    FontSize = 10.5f,
                    TextColor = ResolveAxisColor(Axis.AxisLabel, Index),
                    TextAlignment = UiTextAlignment.Center,
                    VerticalAlignment = UiVerticalAlignment.Center,
                },
            });

            var Input = new TextInputWidget
            {
                Id = Axis.InputId ?? string.Empty,
                Value = Axis.Value ?? string.Empty,
                ReadOnly = ReadOnly,
                Enabled = !ReadOnly,
                Focusable = !ReadOnly,
                ActionName = ReadOnly ? string.Empty : (Axis.ActionName ?? string.Empty),
                KeepFocusOnSubmit = true,
                Style = CompactVectorInputStyle,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(1.0f),
                    Height = UiAxisSize.Fill(),
                },
            };
            if (!ReadOnly)
            {
                var Callback = Axis.OnCommit;
                Input.TextCommitted += Committed =>
                {
                    Callback(Committed);
                };
            }

            Cell.AddChild(Input);
            AxisRow.AddChild(Cell);
        }

        Container.AddChild(AxisRow);
        return Container;
    }

    public static UiWidget CreateSelectFieldRow(
        string Label,
        string? SelectId,
        string CurrentValue,
        IReadOnlyList<(string Id, string Label)> Options,
        bool ReadOnly,
        Action<string> OnChanged,
        string? ActionName = null)
    {
        var Select = new SelectWidget
        {
            Id = SelectId ?? string.Empty,
            SelectedValue = CurrentValue ?? string.Empty,
            Enabled = !ReadOnly,
            Focusable = !ReadOnly,
            ActionName = ReadOnly ? string.Empty : (ActionName ?? string.Empty),
            Style = SelectControlStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(24.0f),
            },
        };
        var SelectOptions = new UiSelectOption[Options.Count];
        for (var Index = 0; Index < Options.Count; Index++)
        {
            SelectOptions[Index] = new UiSelectOption(Options[Index].Id, Options[Index].Label);
        }
        Select.SetOptions(SelectOptions);
        if (!ReadOnly)
        {
            Select.SelectionChanged += NextValue =>
            {
                OnChanged(NextValue);
            };
        }
        return CreateLabeledRow(Label, Select);
    }

    public static UiWidget CreateCheckBoxRow(
        string Label,
        string? CheckBoxId,
        bool Checked,
        bool ReadOnly,
        Action<bool> OnChanged,
        string? ActionName = null)
    {
        var CheckBox = new CheckBoxWidget
        {
            Id = CheckBoxId ?? string.Empty,
            Checked = Checked,
            Enabled = !ReadOnly,
            Focusable = !ReadOnly,
            ActionName = ReadOnly ? string.Empty : (ActionName ?? string.Empty),
            Style = CheckBoxControlStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fixed(22.0f),
                VerticalAlignment = UiAlignment.Center,
            },
        };
        if (!ReadOnly)
        {
            CheckBox.CheckedChanged += NextChecked =>
            {
                OnChanged(NextChecked);
            };
        }
        return CreateLabeledRow(Label, CheckBox);
    }

    public static ButtonWidget CreateButton(
        string? Id,
        string Label,
        Action OnClick,
        bool Enabled = true,
        bool Accent = false,
        bool Danger = false,
        bool Selected = false,
        string? ActionName = null,
        float Height = 26.0f)
    {
        UiInteractiveStyle ResolvedStyle;
        if (Danger)
        {
            ResolvedStyle = DangerButtonStyle;
        }
        else if (Selected)
        {
            ResolvedStyle = SelectedButtonStyle;
        }
        else if (Accent)
        {
            ResolvedStyle = AccentButtonStyle;
        }
        else
        {
            ResolvedStyle = NeutralButtonStyle;
        }

        var Button = new ButtonWidget
        {
            Id = Id ?? string.Empty,
            Text = Label ?? string.Empty,
            Enabled = Enabled,
            Focusable = Enabled,
            IsSelected = Selected,
            ActionName = Enabled ? (ActionName ?? string.Empty) : string.Empty,
            Style = ResolvedStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Auto,
                Height = UiAxisSize.Fixed(Height),
                VerticalAlignment = UiAlignment.Center,
            },
        };
        if (Enabled)
        {
            Button.Clicked += () =>
            {
                OnClick();
            };
        }
        return Button;
    }

    public static PanelWidget CreateColorSwatch(UiColor SwatchColor, float Width = 28.0f, float Height = 14.0f)
    {
        return new PanelWidget
        {
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(Width),
                Height = UiAxisSize.Fixed(Height),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = SwatchColor,
                BorderColor = InputBorderColor,
                BorderThickness = 1.0f,
                CornerRadius = 3.0f,
            },
        };
    }

    public static ScrollViewWidget BuildSourceViewRoot(string SourceText)
    {
        var Scroll = new ScrollViewWidget
        {
            Id = "assetSourceScroll",
            AllowVertical = true,
            AllowHorizontal = false,
            WheelStep = 42.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                ClipContent = true,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = RecessedWellColor,
            },
        };

        var LinesStack = new VerticalStackWidget
        {
            Padding = UiThickness.Symmetric(8.0f, 8.0f),
            Gap = 1.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        var Normalized = (SourceText ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);
        var Lines = Normalized.Split('\n');
        const int MaximumRenderedLines = 160;
        var RenderedLineCount = Math.Min(Lines.Length, MaximumRenderedLines);

        for (var Index = 0; Index < RenderedLineCount; Index++)
        {
            var RawLine = Lines[Index];
            var DisplayLine = RawLine.Length <= 220 ? RawLine : RawLine[..220] + " ...";
            var RowBg = (Index & 1) == 0 ? RecessedWellColor : ZebraRowColor;
            var LineColor = ResolveSourceLineColor(DisplayLine);

            var Row = new HorizontalStackWidget
            {
                Gap = 8.0f,
                Padding = UiThickness.Symmetric(4.0f, 0.0f),
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(17.0f),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = RowBg,
                },
            };

            Row.AddChild(new TextWidget
            {
                Text = (Index + 1).ToString(CultureInfo.InvariantCulture).PadLeft(4),
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(34.0f),
                    Height = UiAxisSize.Fill(),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontRole = UiFontRole.Mono,
                    FontSize = 11.0f,
                    TextColor = TextMutedColor,
                    TextAlignment = UiTextAlignment.Right,
                    VerticalAlignment = UiVerticalAlignment.Center,
                    TextOverflow = UiTextOverflow.Clip,
                },
            });

            Row.AddChild(new PanelWidget
            {
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(1.0f),
                    Height = UiAxisSize.Fill(),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = BorderColor,
                },
            });

            Row.AddChild(new TextWidget
            {
                Text = DisplayLine,
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontRole = UiFontRole.Mono,
                    FontSize = 11.5f,
                    TextColor = LineColor,
                    TextAlignment = UiTextAlignment.Left,
                    VerticalAlignment = UiVerticalAlignment.Center,
                    TextOverflow = UiTextOverflow.Ellipsis,
                },
            });

            LinesStack.AddChild(Row);
        }

        if (Lines.Length > RenderedLineCount)
        {
            var Omitted = Lines.Length - RenderedLineCount;
            LinesStack.AddChild(new TextWidget
            {
                Text = $"{Omitted} additional lines are omitted from the UI preview",
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(24.0f),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = SurfaceColor,
                    BorderColor = BorderColor,
                    BorderThickness = 1.0f,
                    CornerRadius = 3.0f,
                    Padding = UiThickness.Symmetric(8.0f, 3.0f),
                    FontSize = 11.0f,
                    TextColor = WarningColor,
                    VerticalAlignment = UiVerticalAlignment.Center,
                },
            });
        }

        Scroll.AddChild(LinesStack);
        return Scroll;
    }

    public static ScrollViewWidget BuildDiagnosticsViewRoot(IReadOnlyList<AssetDocumentDiagnostic> Diagnostics)
    {
        var (Scroll, Content) = CreateScrollRoot("assetDiagnosticsScroll");
        if (Diagnostics is null || Diagnostics.Count == 0)
        {
            var EmptyCard = new PanelWidget
            {
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = SurfaceColor,
                    BorderColor = BorderColor,
                    BorderThickness = 1.0f,
                    CornerRadius = 4.0f,
                    Padding = UiThickness.Symmetric(10.0f, 9.0f),
                },
            };
            EmptyCard.AddChild(new TextWidget
            {
                Text = "No diagnostics",
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 11.5f,
                    TextColor = TextMutedColor,
                },
            });
            Content.AddChild(EmptyCard);
            return Scroll;
        }

        for (var Index = 0; Index < Diagnostics.Count; Index++)
        {
            var Item = Diagnostics[Index];
            var SeverityLower = (Item.Severity ?? string.Empty).ToLowerInvariant();
            UiColor Accent;
            UiColor CardBg;
            if (SeverityLower == "error")
            {
                Accent = DangerColor;
                CardBg = new UiColor(50, 31, 35, 255);
            }
            else if (SeverityLower == "warning")
            {
                Accent = WarningColor;
                CardBg = new UiColor(49, 42, 29, 255);
            }
            else
            {
                Accent = AccentColor;
                CardBg = new UiColor(31, 39, 50, 255);
            }

            var Card = new PanelWidget
            {
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = CardBg,
                    BorderColor = Accent,
                    BorderThickness = 1.0f,
                    CornerRadius = 4.0f,
                    Padding = new UiThickness(9.0f, 7.0f, 9.0f, 8.0f),
                },
            };
            var Stack = new VerticalStackWidget
            {
                Gap = 3.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
            };
            var Header = new HorizontalStackWidget
            {
                Gap = 6.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
            };
            Header.AddChild(new TextWidget
            {
                Text = string.IsNullOrWhiteSpace(Item.Severity) ? "INFO" : Item.Severity.ToUpperInvariant(),
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Auto,
                    Height = UiAxisSize.Fixed(16.0f),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontRole = UiFontRole.Bold,
                    FontSize = 10.5f,
                    TextColor = Accent,
                    VerticalAlignment = UiVerticalAlignment.Center,
                },
            });
            Header.AddChild(new TextWidget
            {
                Text = Item.Code ?? string.Empty,
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(16.0f),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontRole = UiFontRole.Bold,
                    FontSize = 11.0f,
                    TextColor = TextPrimaryColor,
                    VerticalAlignment = UiVerticalAlignment.Center,
                    TextOverflow = UiTextOverflow.Ellipsis,
                },
            });
            Stack.AddChild(Header);
            Stack.AddChild(new TextWidget
            {
                Text = Item.Message ?? string.Empty,
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 11.5f,
                    TextColor = TextSecondaryColor,
                    TextOverflow = UiTextOverflow.Wrap,
                },
            });
            Card.AddChild(Stack);
            Content.AddChild(Card);
        }

        return Scroll;
    }

    private static HorizontalStackWidget CreateLabeledRow(string Label, UiWidget Editor)
    {
        var Row = new HorizontalStackWidget
        {
            Gap = 6.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        Row.AddChild(new TextWidget
        {
            Text = Label ?? string.Empty,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(84.0f),
                Height = UiAxisSize.Fixed(24.0f),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.0f,
                TextColor = TextSecondaryColor,
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Ellipsis,
            },
        });
        Row.AddChild(Editor);
        return Row;
    }

    private static UiColor ResolveAxisColor(string? AxisLabel, int Index)
    {
        if (!string.IsNullOrEmpty(AxisLabel))
        {
            var Upper = AxisLabel.Trim().ToUpperInvariant();
            if (Upper == "X" || Upper == "R")
            {
                return AxisRedColor;
            }
            if (Upper == "Y" || Upper == "G")
            {
                return AxisGreenColor;
            }
            if (Upper == "Z" || Upper == "B")
            {
                return AxisBlueColor;
            }
            if (Upper == "W" || Upper == "A")
            {
                return AxisAlphaColor;
            }
        }
        return Index switch
        {
            0 => AxisRedColor,
            1 => AxisGreenColor,
            2 => AxisBlueColor,
            3 => AxisAlphaColor,
            _ => TextMutedColor,
        };
    }

    private static UiColor ResolveSourceLineColor(string Line)
    {
        var Trimmed = Line.TrimStart();
        if (Trimmed.Length == 0)
        {
            return TextMutedColor;
        }
        if (Trimmed.StartsWith("\"", StringComparison.Ordinal) && Trimmed.Contains("\":", StringComparison.Ordinal))
        {
            return new UiColor(168, 208, 250, 255);
        }
        if (Trimmed == "{" || Trimmed == "}" || Trimmed == "}," || Trimmed == "[" || Trimmed == "]" || Trimmed == "],")
        {
            return TextSecondaryColor;
        }
        return TextPrimaryColor;
    }

    private static UiInteractiveStyle CreateButtonStyle(
        UiColor NormalBg,
        UiColor NormalBorder,
        UiColor NormalText,
        UiColor HoverBg,
        UiColor HoverBorder,
        UiColor PressedBg)
    {
        return new UiInteractiveStyle
        {
            Normal = new UiVisualStateStyle
            {
                Background = UiBrush.Solid(NormalBg),
                BorderColor = NormalBorder,
                TextColor = NormalText,
            },
            Hovered = new UiVisualStateStyle
            {
                Background = UiBrush.Solid(HoverBg),
                BorderColor = HoverBorder,
                TextColor = new UiColor(246, 250, 255, 255),
            },
            Pressed = new UiVisualStateStyle
            {
                Background = UiBrush.Solid(PressedBg),
                BorderColor = HoverBorder,
                TextColor = new UiColor(246, 250, 255, 255),
            },
            Disabled = new UiVisualStateStyle
            {
                Background = UiBrush.Solid(new UiColor(31, 35, 43, 255)),
                BorderColor = BorderColor,
                TextColor = TextMutedColor,
            },
            BorderThickness = 1.0f,
            CornerRadius = 3.0f,
            FontSize = 11.5f,
            Padding = UiThickness.Symmetric(10.0f, 3.0f),
            TransitionSeconds = 0.05f,
        };
    }
}
