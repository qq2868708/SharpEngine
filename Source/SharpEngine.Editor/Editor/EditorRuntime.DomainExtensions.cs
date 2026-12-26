using System.Text;
using SharpEngine.Editor.Layout;
using SharpEngine.Interop;
using SharpEngine.Logging;
using SharpEngine.UI;

namespace SharpEngine.Editor;

public sealed partial class EditorRuntime
{
    private sealed class DynamicPaneRegistration
    {
        public DynamicPaneRegistration(
            IEditorPaneExtension Extension,
            string PaneId,
            string Title,
            string SlotId,
            UiHost CanvasHost,
            EditorPaneContext PaneContext)
        {
            this.Extension = Extension;
            this.PaneId = PaneId;
            this.Title = Title;
            this.SlotId = SlotId;
            this.CanvasHost = CanvasHost;
            this.PaneContext = PaneContext;
        }

        public IEditorPaneExtension Extension
        {
            get;
        }

        public string PaneId
        {
            get;
        }

        public string Title
        {
            get;
        }

        public string SlotId
        {
            get;
        }

        public UiHost CanvasHost
        {
            get;
        }

        public EditorPaneContext PaneContext
        {
            get;
        }

        public bool WasVisible
        {
            get;
            set;
        }

        public IDisposable? CommandRegistration
        {
            get;
            set;
        }

        public IDisposable? MenuRegistration
        {
            get;
            set;
        }
    }

    private sealed class ViewportOverlayRegistration
    {
        public ViewportOverlayRegistration(
            IViewportOverlayExtension Extension,
            string OverlayId,
            string SlotId,
            UiHost CanvasHost,
            EditorViewportOverlayContext OverlayContext)
        {
            this.Extension = Extension;
            this.OverlayId = OverlayId;
            this.SlotId = SlotId;
            this.CanvasHost = CanvasHost;
            this.OverlayContext = OverlayContext;
        }

        public IViewportOverlayExtension Extension
        {
            get;
        }

        public string OverlayId
        {
            get;
        }

        public string SlotId
        {
            get;
        }

        public UiHost CanvasHost
        {
            get;
        }

        public EditorViewportOverlayContext OverlayContext
        {
            get;
        }

        public bool LastVisible
        {
            get;
            set;
        }
    }

    internal bool IsDynamicPaneRegistered(string PaneId)
    {
        return DynamicPanes.ContainsKey(PaneId);
    }

    internal bool IsPaneVisibleFromExtension(string PaneId)
    {
        return IsPaneVisible(PaneId);
    }

    internal void SelectEntityFromExtension(string EntityId)
    {
        if (_world is null)
        {
            return;
        }
        SelectEntity(EntityId);
    }

    internal void SelectSceneFromExtension()
    {
        if (_world is null)
        {
            return;
        }
        InvokeUiAction("editor.select-scene");
    }

    internal void SelectAssetFromExtension(string AssetId)
    {
        if (_assets is null)
        {
            return;
        }
        SelectAsset(AssetId);
    }

    internal bool UndoWorldFromExtension()
    {
        if (PlayState != EditorPlayState.Stopped || _authoring is null)
        {
            return false;
        }
        var Result = _authoring.Undo(_authoring.DocumentRevision);
        if (!Result.Success)
        {
            SetStatus(Result.Message);
            return false;
        }
        RefreshHierarchy();
        RefreshInspector();
        RefreshWorldTitle();
        MarkExtensionUiDirty();
        SetStatus($"{Result.Message} · revision {Result.AfterRevision}");
        return true;
    }

    internal bool RedoWorldFromExtension()
    {
        if (PlayState != EditorPlayState.Stopped || _authoring is null)
        {
            return false;
        }
        var Result = _authoring.Redo(_authoring.DocumentRevision);
        if (!Result.Success)
        {
            SetStatus(Result.Message);
            return false;
        }
        RefreshHierarchy();
        RefreshInspector();
        RefreshWorldTitle();
        MarkExtensionUiDirty();
        SetStatus($"{Result.Message} · revision {Result.AfterRevision}");
        return true;
    }

    internal bool SaveWorldFromExtension()
    {
        return SaveWorld();
    }

    internal void StepPlayFromExtension()
    {
        Instance?.Step();
        if (_runtimeWorld is not null)
        {
            _world!.ApplyRuntimeFrame(_runtimeWorld.Frame);
        }
        RefreshInspector();
    }

    internal void RefreshInspectorFromExtension()
    {
        NotifyPropertyInspectorChanged();
    }

    internal void HidePane(string PaneId)
    {
        if (_layout is null || (!EditorPaneIds.IsBuiltIn(PaneId) && !IsDynamicPaneRegistered(PaneId)))
        {
            throw new ArgumentException($"Unknown editor pane '{PaneId}'", nameof(PaneId));
        }
        if (IsPaneVisible(PaneId))
        {
            ApplyLayout(new EditorLayoutCommand(EditorLayoutCommandKind.HidePane, PaneId));
        }
    }

    internal IDisposable RegisterDynamicPane(IEditorPaneExtension Extension)
    {
        ArgumentNullException.ThrowIfNull(Extension);
        var PaneId = EditorExtensionIds.Validate(Extension.PaneId, nameof(Extension.PaneId));
        var Title = EditorExtensionIds.RequireLabel(Extension.Title, nameof(Extension.Title));
        if (EditorPaneIds.IsBuiltIn(PaneId) || DynamicPanes.ContainsKey(PaneId))
        {
            throw new ArgumentException($"Pane '{PaneId}' is already registered", nameof(Extension));
        }

        var SlotId = "ext.pane." + PaneId;
        var CanvasHost = new UiHost("main", SlotId);
        CanvasHost.EmbeddedOnly = NativeUiBridge.HasWindowShellApi;
        CanvasHost.TexturePathResolver = UriOrPath => UiEditorHostBridge.ResolveTexturePath(_assets, UriOrPath);
        var PaneContext = new EditorPaneContext(
            PaneId,
            SlotId,
            CanvasHost,
            _context,
            Services,
            Services,
            Services,
            _assets);
        CanvasHost.Root = Extension.BuildRoot(PaneContext);

        var Entry = new DynamicPaneRegistration(Extension, PaneId, Title, SlotId, CanvasHost, PaneContext);
        NativeCanvases.Register(SlotId, CanvasHost);
        DynamicPanes.Add(PaneId, Entry);
        TryRegisterPaneMenuEntry(Entry);

        if (_layout is not null)
        {
            _layout.RegisterDynamicPane(PaneId, Extension.DefaultVisible);
            Entry.WasVisible = IsPaneVisible(PaneId);
            if (Entry.WasVisible)
            {
                CanvasHost.Update(0.0f, 420.0f, 280.0f);
            }
            RefreshDockUiAndContents();
        }
        MarkExtensionUiDirty();

        return new EditorRegistration(() => UnregisterDynamicPane(Entry));
    }

    internal IDisposable RegisterViewportOverlay(IViewportOverlayExtension Extension)
    {
        ArgumentNullException.ThrowIfNull(Extension);
        var OverlayId = EditorExtensionIds.Validate(Extension.Id, nameof(Extension.Id));
        if (ViewportOverlays.Any(Item => string.Equals(Item.OverlayId, OverlayId, StringComparison.Ordinal)))
        {
            throw new ArgumentException($"Viewport overlay '{OverlayId}' is already registered", nameof(Extension));
        }

        var SlotId = "ext.overlay." + OverlayId;
        var CanvasHost = new UiHost("main", SlotId);
        CanvasHost.EmbeddedOnly = NativeUiBridge.HasWindowShellApi;
        CanvasHost.TexturePathResolver = UriOrPath => UiEditorHostBridge.ResolveTexturePath(_assets, UriOrPath);
        var OverlayContext = new EditorViewportOverlayContext(
            OverlayId,
            SlotId,
            CanvasHost,
            _context,
            Services,
            Services,
            Services);
        CanvasHost.Root = Extension.BuildRoot(OverlayContext);

        var Entry = new ViewportOverlayRegistration(Extension, OverlayId, SlotId, CanvasHost, OverlayContext);
        NativeCanvases.Register(SlotId, CanvasHost);
        Entry.LastVisible = SafeIsOverlayVisible(Extension, OverlayContext);
        if (Entry.LastVisible)
        {
            CanvasHost.Update(
                0.0f,
                Math.Clamp(Extension.Width, 32, 1280),
                Math.Clamp(Extension.Height, 24, 960));
        }
        ViewportOverlays.Add(Entry);
        MarkExtensionUiDirty();

        return new EditorRegistration(() =>
        {
            ViewportOverlays.Remove(Entry);
            NativeCanvases.Unregister(Entry.SlotId);
            MarkExtensionUiDirty();
        });
    }

    private void UnregisterDynamicPane(DynamicPaneRegistration Entry)
    {
        DynamicPaneRegistration? Current;
        if (!DynamicPanes.TryGetValue(Entry.PaneId, out Current) || !ReferenceEquals(Current, Entry))
        {
            return;
        }
        DynamicPanes.Remove(Entry.PaneId);
        if (Entry.WasVisible)
        {
            try
            {
                Entry.Extension.OnClosed(Entry.PaneContext);
            }
            catch (Exception Exception)
            {
                SharpLog.Error("EditorExtension", $"Pane '{Entry.PaneId}' OnClosed failed", Exception);
            }
            Entry.WasVisible = false;
        }
        Entry.CanvasHost.ClearNativeSubmission();
        _layout?.UnregisterDynamicPane(Entry.PaneId);
        NativeCanvases.Unregister(Entry.SlotId);
        Entry.MenuRegistration?.Dispose();
        Entry.MenuRegistration = null;
        Entry.CommandRegistration?.Dispose();
        Entry.CommandRegistration = null;
        if (_world is not null && _layout is not null)
        {
            RefreshDockUiAndContents();
        }
        MarkExtensionUiDirty();
    }

    private void SyncDynamicPanesToLayout()
    {
        if (_layout is null || DynamicPanes.Count == 0)
        {
            return;
        }
        foreach (var Entry in DynamicPanes.Values)
        {
            if (!_layout.IsDynamicPane(Entry.PaneId))
            {
                _layout.RegisterDynamicPane(Entry.PaneId, Entry.Extension.DefaultVisible);
            }
            Entry.WasVisible = IsPaneVisible(Entry.PaneId);
            if (Entry.WasVisible)
            {
                Entry.CanvasHost.Update(0.0f, 420.0f, 280.0f);
            }
        }
    }

    private void NotifyHiddenDynamicPanesAfterReset()
    {
        if (_layout is null || DynamicPanes.Count == 0)
        {
            return;
        }
        foreach (var Entry in DynamicPanes.Values.ToArray())
        {
            var Visible = IsPaneVisible(Entry.PaneId);
            if (Entry.WasVisible && !Visible)
            {
                try
                {
                    Entry.Extension.OnClosed(Entry.PaneContext);
                }
                catch (Exception Exception)
                {
                    SharpLog.Error("EditorExtension", $"Pane '{Entry.PaneId}' OnClosed failed", Exception);
                }
                Entry.CanvasHost.ClearNativeSubmission();
            }
            Entry.WasVisible = Visible;
        }
    }

    private void EnsureDynamicPaneMenuItems()
    {
        foreach (var Entry in DynamicPanes.Values)
        {
            TryRegisterPaneMenuEntry(Entry);
        }
    }

    private void TryRegisterPaneMenuEntry(DynamicPaneRegistration Entry)
    {
        if (Entry.CommandRegistration is not null || !HasViewPanesMenu())
        {
            return;
        }
        var CommandId = "view.pane." + Entry.PaneId;
        var PaneId = Entry.PaneId;
        Entry.CommandRegistration = _commands.RegisterOwned(new EditorCommand(
            CommandId,
            Entry.Title,
            _ => InvokeUiAction("editor.dock-toggle:" + PaneId),
            getChecked: _ => IsPaneVisible(PaneId)));
        Entry.MenuRegistration = _menus.RegisterItem(new EditorMenuItem("view", "panes", CommandId, 700));
    }

    private bool HasViewPanesMenu()
    {
        return _menus.Menus.Any(Menu => string.Equals(Menu.Id, "view", StringComparison.Ordinal)) &&
            _menus.OrderedCategories("view").Any(Category => string.Equals(Category.Id, "panes", StringComparison.Ordinal));
    }

    private void ClearDynamicExtensionSurfaces()
    {
        foreach (var Entry in DynamicPanes.Values.ToArray())
        {
            UnregisterDynamicPane(Entry);
        }
        foreach (var Entry in ViewportOverlays.ToArray())
        {
            NativeCanvases.Unregister(Entry.SlotId);
        }
        ViewportOverlays.Clear();
    }

    private void TickDynamicUiExtensions(float DeltaSeconds)
    {
        if (DynamicPanes.Count > 0)
        {
            var Entries = DynamicPanes.Values.ToArray();
            for (var Index = 0; Index < Entries.Length; Index++)
            {
                var Entry = Entries[Index];
                var Visible = IsPaneVisible(Entry.PaneId);
                if (Entry.WasVisible && !Visible)
                {
                    try
                    {
                        Entry.Extension.OnClosed(Entry.PaneContext);
                    }
                    catch (Exception Exception)
                    {
                        SharpLog.Error("EditorExtension", $"Pane '{Entry.PaneId}' OnClosed failed", Exception);
                    }
                    Entry.CanvasHost.ClearNativeSubmission();
                }
                Entry.WasVisible = Visible;
                if (!Visible)
                {
                    continue;
                }
                try
                {
                    Entry.Extension.Tick(Entry.PaneContext, DeltaSeconds);
                }
                catch (Exception Exception)
                {
                    SharpLog.Error("EditorExtension", $"Pane '{Entry.PaneId}' Tick failed", Exception);
                }
                var Location = FindPaneGroup(Entry.PaneId);
                var OwningHostId = Location.HostId ?? "main";
                Entry.CanvasHost.HostId = OwningHostId;
                UiRect PaneBounds;
                if (TryGetNativeElementRect(OwningHostId, "extPaneCanvas-" + Entry.PaneId, out PaneBounds) &&
                    PaneBounds.Width > 1.0f &&
                    PaneBounds.Height > 1.0f)
                {
                    Entry.CanvasHost.Update(DeltaSeconds, PaneBounds.Width, PaneBounds.Height);
                }
                else if (!HasLiveUi)
                {
                    Entry.CanvasHost.Update(DeltaSeconds, 420.0f, 280.0f);
                }
            }
        }

        if (ViewportOverlays.Count > 0)
        {
            var Overlays = ViewportOverlays.ToArray();
            for (var Index = 0; Index < Overlays.Length; Index++)
            {
                var Entry = Overlays[Index];
                try
                {
                    Entry.Extension.Tick(Entry.OverlayContext, DeltaSeconds);
                }
                catch (Exception Exception)
                {
                    SharpLog.Error("EditorExtension", $"Viewport overlay '{Entry.OverlayId}' Tick failed", Exception);
                }
                var Visible = SafeIsOverlayVisible(Entry.Extension, Entry.OverlayContext);
                if (Visible != Entry.LastVisible)
                {
                    Entry.LastVisible = Visible;
                    MarkExtensionUiDirty();
                }
                if (!Visible)
                {
                    continue;
                }
                UiRect OverlayBounds;
                if (TryGetNativeElementRect("main", "extOverlayCanvas-" + Entry.OverlayId, out OverlayBounds) &&
                    OverlayBounds.Width > 1.0f &&
                    OverlayBounds.Height > 1.0f)
                {
                    Entry.CanvasHost.Update(DeltaSeconds, OverlayBounds.Width, OverlayBounds.Height);
                }
                else if (!HasLiveUi)
                {
                    Entry.CanvasHost.Update(
                        DeltaSeconds,
                        Math.Clamp(Entry.Extension.Width, 32, 1280),
                        Math.Clamp(Entry.Extension.Height, 24, 960));
                }
            }
        }
    }

    internal bool TryGetDynamicPaneHost(
        string PaneId,
        out string SlotId,
        out string ElementId,
        out UiHost? CanvasHost)
    {
        DynamicPaneRegistration? Entry;
        if (DynamicPanes.TryGetValue(PaneId, out Entry) && Entry is not null)
        {
            SlotId = Entry.SlotId;
            ElementId = "extPaneCanvas-" + Entry.PaneId;
            CanvasHost = Entry.CanvasHost;
            return true;
        }
        SlotId = string.Empty;
        ElementId = string.Empty;
        CanvasHost = null;
        return false;
    }

    internal readonly record struct VisibleViewportOverlayInfo(
        string OverlayId,
        string SlotId,
        string ElementId,
        UiHost CanvasHost,
        EditorViewportOverlayAnchor Anchor,
        int Width,
        int Height);

    internal IReadOnlyList<VisibleViewportOverlayInfo> SnapshotVisibleViewportOverlays()
    {
        if (ViewportOverlays.Count == 0)
        {
            return Array.Empty<VisibleViewportOverlayInfo>();
        }
        var Ordered = ViewportOverlays
            .OrderBy(Item => Item.Extension.Order)
            .ThenBy(Item => Item.OverlayId, StringComparer.Ordinal)
            .ToArray();
        var Result = new List<VisibleViewportOverlayInfo>(Ordered.Length);
        for (var Index = 0; Index < Ordered.Length; Index++)
        {
            var Entry = Ordered[Index];
            var Visible = SafeIsOverlayVisible(Entry.Extension, Entry.OverlayContext);
            Entry.LastVisible = Visible;
            if (!Visible)
            {
                continue;
            }
            Result.Add(new VisibleViewportOverlayInfo(
                Entry.OverlayId,
                Entry.SlotId,
                "extOverlayCanvas-" + Entry.OverlayId,
                Entry.CanvasHost,
                Entry.Extension.Anchor,
                Math.Clamp(Entry.Extension.Width, 32, 1280),
                Math.Clamp(Entry.Extension.Height, 24, 960)));
        }
        return Result;
    }

    private Dictionary<string, string>? CollectDynamicPaneTitles()
    {
        if (DynamicPanes.Count == 0)
        {
            return null;
        }
        var Titles = new Dictionary<string, string>(DynamicPanes.Count, StringComparer.Ordinal);
        foreach (var Pair in DynamicPanes)
        {
            Titles[Pair.Key] = Pair.Value.Title;
        }
        return Titles;
    }

    private string BuildViewportExtensionOverlaysMarkup()
    {
        if (ViewportOverlays.Count == 0)
        {
            return string.Empty;
        }
        var Ordered = ViewportOverlays
            .OrderBy(Item => Item.Extension.Order)
            .ThenBy(Item => Item.OverlayId, StringComparer.Ordinal)
            .ToArray();
        var Markup = new StringBuilder();
        for (var Index = 0; Index < Ordered.Length; Index++)
        {
            var Entry = Ordered[Index];
            var Visible = SafeIsOverlayVisible(Entry.Extension, Entry.OverlayContext);
            Entry.LastVisible = Visible;
            if (!Visible)
            {
                continue;
            }
            var Width = Math.Clamp(Entry.Extension.Width, 32, 1280);
            var Height = Math.Clamp(Entry.Extension.Height, 24, 960);
            var AnchorCss = Entry.Extension.Anchor switch
            {
                EditorViewportOverlayAnchor.TopLeft => "top:46px;left:17px;",
                EditorViewportOverlayAnchor.BottomLeft => "bottom:12px;left:17px;",
                EditorViewportOverlayAnchor.BottomRight => "bottom:12px;right:17px;",
                _ => "top:46px;right:17px;",
            };
            var EscapedId = Escape(Entry.OverlayId);
            Markup.Append("<div class=\"viewport-extension-overlay\" style=\"")
                .Append(AnchorCss)
                .Append("width:").Append(Width).Append("px;height:").Append(Height).Append("px;\">")
                .Append("<viewport id=\"extOverlayCanvas-").Append(EscapedId)
                .Append("\" data-native-ui-canvas=\"").Append(Escape(Entry.SlotId))
                .Append("\" style=\"width:").Append(Width).Append("px;height:").Append(Height).Append("px;\" tabindex=\"0\" />")
                .Append("</div>");
        }
        return Markup.ToString();
    }

    private static bool SafeIsOverlayVisible(
        IViewportOverlayExtension Extension,
        EditorViewportOverlayContext Context)
    {
        try
        {
            return Extension.IsVisible(Context);
        }
        catch (Exception Exception)
        {
            SharpLog.Error("EditorExtension", $"Viewport overlay '{Context.OverlayId}' IsVisible failed", Exception);
            return false;
        }
    }
}
