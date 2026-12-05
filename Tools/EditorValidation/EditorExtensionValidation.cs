using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using SharpEngine.Assets;
using SharpEngine.Editor;
using SharpEngine.Editor.Layout;
using SharpEngine.UI;
using SharpEngine.World;
using SharpEngine.Timeline;

// Exercise the public API with the same versioned native callback boundary used
// by the editor, without a window. UI assertions inspect the submitted RML.
internal static unsafe class EditorExtensionValidation
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeApi
    {
        public uint Version;
        public nint SetWindowTitle, BeginUi, UiPanel, UiText, UiButton, EndUi, UiInput;
        public delegate* unmanaged[Cdecl]<byte*, byte*, void> SetUiText;
        public delegate* unmanaged[Cdecl]<float*, float*, float*, float*, byte> GetViewportRect;
        public nint SubmitViewportFrame;
        public delegate* unmanaged[Cdecl]<byte*, byte*, void> SetUiMarkup;
        public delegate* unmanaged[Cdecl]<byte*, byte*, byte*, void> SetUiProperty;
        public nint ViewportInput;
    }

    private static readonly Dictionary<string, string> Text = new();
    private static string _toolbar = "";
    private static string _menus = "";
    private static string _contextMenu = "";
    private static string ViewportOverlaysMarkup = "";
    private static string ComponentInspectorMarkup = "";
    private static int _toolbarUpdates;
    private static readonly Dictionary<string, string> Properties = new();

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void SetText(byte* id, byte* value) =>
        Text[Marshal.PtrToStringUTF8((nint)id)!] = Marshal.PtrToStringUTF8((nint)value)!;

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void SetMarkup(byte* id, byte* value)
    {
        var key = Marshal.PtrToStringUTF8((nint)id)!;
        var markup = Marshal.PtrToStringUTF8((nint)value)!;
        if (key == "toolbarLeft") { _toolbar = markup; _toolbarUpdates++; }
        else if (key == "topMenus") _menus = markup;
        else if (key == "contextMenu") _contextMenu = markup;
        else if (key == "viewportExtensionOverlays") ViewportOverlaysMarkup = markup;
        else if (key == "componentInspector") ComponentInspectorMarkup = markup;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void SetProperty(byte* id, byte* name, byte* value) =>
        Properties[$"{Marshal.PtrToStringUTF8((nint)id)}.{Marshal.PtrToStringUTF8((nint)name)}"] =
            Marshal.PtrToStringUTF8((nint)value)!;

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static byte NoViewport(float* x, float* y, float* width, float* height) => 0;

    private static XElement Toolbar() => XElement.Parse($"<root>{_toolbar}</root>");
    private static XElement Menus() => XElement.Parse($"<root>{_menus}</root>");
    private static XElement ContextMenu() => XElement.Parse($"<root>{_contextMenu}</root>");

    public static void Run(Action<bool, string> require)
    {
        Text.Clear();
        Properties.Clear();
        var api = new NativeApi
        {
            Version = 6, SetUiText = &SetText, GetViewportRect = &NoViewport,
            SetUiMarkup = &SetMarkup, SetUiProperty = &SetProperty,
        };
        var runtime = new EditorRuntime(0, 1440, 900, (nint)(&api));
        runtime.Initialize();
        try
        {
            var contentResourceRejected = false;
            try
            {
                _ = new EditorToolbarTool("validation.invalid-resource", "validation",
                    "Invalid", ["validation.invalid"], icon:
                        "sharpengine-resource://project/Plugins/ValidationPlugin/Content/icon.tga");
            }
            catch (ArgumentException) { contentResourceRejected = true; }
            require(contentResourceRejected,
                "Editor resource URIs must reject Plugin Content paths");
            var module = new TransformExtension();
            var registration = runtime.RegisterExtension(module);
            var PluginAsset = runtime.Assets!.Assets.Single(asset =>
                string.Equals(asset.Type, "PluginData", StringComparison.OrdinalIgnoreCase));
            var OpenedBy = string.Empty;
            using var DefaultAssetOpener = runtime.AssetOpeners.Register(new EditorAssetOpener(
                "validation.plugin-default", "PluginData", _ => OpenedBy = "default"));
            using var ProjectAssetOpener = runtime.AssetOpeners.Register(new EditorAssetOpener(
                "validation.plugin-project", "PluginData", _ => OpenedBy = "project", Priority: 10));
            require(runtime.AssetOpeners.Resolve(PluginAsset)?.Id == "validation.plugin-project",
                "A higher-priority project opener must override the type default");
            using var SpecificAssetOpener = runtime.AssetOpeners.Register(new EditorAssetOpener(
                "validation.plugin-specific", "PluginData", _ => OpenedBy = "specific",
                AssetId: PluginAsset.Id));
            require(runtime.AssetOpeners.Resolve(PluginAsset)?.Id == "validation.plugin-specific",
                "An asset-specific opener must override a type-wide opener");
            var OpenedAsset = runtime.OpenAsset(PluginAsset.Id);
            require(OpenedAsset.Success && OpenedBy == "specific" &&
                OpenedAsset.OpenerId == "validation.plugin-specific",
                "OpenAsset must execute the resolved opener and report its stable ID");
            SpecificAssetOpener.Dispose();
            require(runtime.AssetOpeners.Resolve(PluginAsset)?.Id == "validation.plugin-project",
                "Disposing an asset-specific opener must restore the project override");
            var TimelineExtensionType = typeof(TimelineEditorModule).Assembly.GetType(
                "SharpEngine.Timeline.TimelineEditorExtension", throwOnError: true)!;
            var TimelineExtension = (IEditorExtension)Activator.CreateInstance(
                TimelineExtensionType, nonPublic: true)!;
            using var TimelineRegistration = runtime.RegisterExtension(TimelineExtension);
            var AnimationAssembly = typeof(SharpEngine.Animation.AnimationEditorModule).Assembly;
            require(AnimationAssembly != typeof(TimelineEditorModule).Assembly &&
                !typeof(TimelineEditorModule).Assembly.GetReferencedAssemblies().Any(Assembly => Assembly.Name == AnimationAssembly.GetName().Name),
                "Animation.Editor must consume Timeline.Editor without a reverse assembly dependency");
            var SkeletalExtensionType = AnimationAssembly.GetType(
                "SharpEngine.Animation.SkeletalAnimationEditorExtension", throwOnError: true)!;
            var SkeletalExtension = (IEditorExtension)Activator.CreateInstance(SkeletalExtensionType, nonPublic: true)!;
            using var SkeletalRegistration = runtime.RegisterExtension(SkeletalExtension);
            var StateMachineExtensionType = AnimationAssembly.GetType(
                "SharpEngine.Animation.AnimationStateMachineEditorExtension", throwOnError: true)!;
            var StateMachineExtension = (IEditorExtension)Activator.CreateInstance(StateMachineExtensionType, nonPublic: true)!;
            using var StateMachineRegistration = runtime.RegisterExtension(StateMachineExtension);
            var RobotWalkOpen = runtime.OpenAsset("engine://animations/robot-walk");
            require(RobotWalkOpen.Success &&
                RobotWalkOpen.OpenerId == "engine.skeletal-animation-editor" &&
                runtime.DescribeEditorJson().Contains("engine://animations/robot-walk",
                    StringComparison.Ordinal) &&
                runtime.DescribeEditorJson().Contains("\"editorId\": \"skeletal-animation-editor\"",
                    StringComparison.Ordinal) &&
                runtime.DescribeEditorJson().Contains("\"timeline\"", StringComparison.Ordinal),
                "The dedicated SkeletalAnimation opener must compose the preview, Timeline and Details panes");
            var UefnIdleOpen = runtime.OpenAsset("engine://animations/uefn-mannequin-idle");
            require(UefnIdleOpen.Success &&
                runtime.DescribeEditorJson().Contains(
                    "engine://animations/uefn-mannequin-idle",
                    StringComparison.Ordinal) &&
                runtime.DescribeEditorJson().Contains(
                    "engine://animations/robot-walk",
                    StringComparison.Ordinal) &&
                runtime.DescribeEditorJson().Split("\"editorId\": \"skeletal-animation-editor\"",
                    StringSplitOptions.None).Length >= 3,
                "Different SkeletalAnimation assets must own independent editor roots");
            var RobotWalkReopen = runtime.OpenAsset("engine://animations/robot-walk");
            require(RobotWalkReopen.Success && RobotWalkReopen.Code == "ASSET_EDITOR_REUSED",
                "Opening the same SkeletalAnimation must reuse its existing editor root");
            var LocomotionOpen = runtime.OpenAsset(
                "engine://animation-state-machines/uefn-mannequin-locomotion");
            var LocomotionEditor = runtime.DescribeEditorJson();
            require(LocomotionOpen.Success &&
                LocomotionOpen.OpenerId == "engine.animation-state-machine-editor" &&
                LocomotionEditor.Contains("AnimationStateMachine", StringComparison.Ordinal) &&
                LocomotionEditor.Contains("uefn-mannequin-locomotion", StringComparison.Ordinal) &&
                LocomotionEditor.Contains("\"stateCount\"", StringComparison.Ordinal),
                "AnimationStateMachine assets must use the unified opener flow and custom editor");
            require(runtime.CustomBars.RegisteredSurfaces.Any(surface =>
                    surface.Id == EditorCustomBarRegistry.ViewportSurfaceId),
                "The main editor must retain its Viewport CustomBar surface");
            using var projectCategory = runtime.Menus.RegisterCategory(new EditorMenuCategory(
                "file", "validation-tools", 350));
            using var projectItem = runtime.Menus.RegisterItem(new EditorMenuItem(
                "file", "validation-tools", "validation.reset", 100));
            var checkedState = false;
            using var checkedCommand = runtime.Commands.Register(new EditorCommand(
                "validation.checked", "Checked State", _ => checkedState = !checkedState,
                getChecked: _ => checkedState));
            using var checkedCategory = runtime.Menus.RegisterCategory(new EditorMenuCategory(
                "file", "validation-state", 360));
            using var checkedItem = runtime.Menus.RegisterItem(new EditorMenuItem(
                "file", "validation-state", "validation.checked", 100));
            using var objectCategory = runtime.ContextMenus.RegisterCategory(
                new EditorContextMenuCategory(EditorContextMenuKind.Object, "tools"));
            using var objectItem = runtime.ContextMenus.RegisterItem(
                new EditorContextMenuItem(EditorContextMenuKind.Object, "tools", "validation.reset"));
            runtime.Update(0);
            var button = Toolbar().Descendants("button").Single(element =>
                (string?)element.Attribute("data-action") == "editor.command:validation.reset");
            require(button.Value.Contains("Reset <&>\"", StringComparison.Ordinal) &&
                (string?)button.Attribute("data-action") == "editor.command:validation.reset" &&
                (string?)button.Parent!.Parent!.Attribute("data-category") == "project-test",
                "Project registration must publish escaped, actionable RML to the native UI");
            require(button.Descendants("span").Any(element =>
                    element.Value == "Reset <selected> & transform"),
                "Toolbar tooltips must preserve escaped project text");
            require(Menus().Descendants("button").Any(element => element.Value == "File") &&
                Menus().Descendants("button").Any(element =>
                    (string?)element.Attribute("data-action") == "editor.command:validation.reset"),
                "A project must extend the engine-created File menu with command placement");
            var checkedMenuItem = Menus().Descendants("button").Single(element =>
                (string?)element.Attribute("data-action") == "editor.command:validation.checked");
            require(checkedMenuItem.Descendants("span").First().Value == "[ ]",
                "GetChecked false must render an unchecked indicator");
            runtime.InvokeUiAction("editor.command:validation.checked");
            runtime.Update(0);
            checkedMenuItem = Menus().Descendants("button").Single(element =>
                (string?)element.Attribute("data-action") == "editor.command:validation.checked");
            require(checkedState && checkedMenuItem.Descendants("span").First().Value == "[x]",
                "Menu check state must be read back from GetChecked after execution");

            runtime.InvokeUiAction("editor.context:120:140:object::player");
            require(runtime.Selection.Kind == EditorSelectionKind.Entity &&
                runtime.Selection.Id == "player" &&
                ContextMenu().Descendants("button").Any(element =>
                    (string?)element.Attribute("id") == "context-command-validation.reset") &&
                Properties["contextMenu.left"] == "120px" &&
                Properties["contextMenu.top"] == "140px" &&
                Properties["contextMenu.display"] == "block",
                "Object context requests must select their target and publish a positioned menu");

            runtime.Update(0);
            var updateCount = _toolbarUpdates;
            runtime.Update(0);
            require(updateCount == _toolbarUpdates,
                "An unchanged command state must preserve the existing native UI controls");
            module.Enabled = false;
            runtime.Update(0);
            // A disabled control has no data-action by contract, so it is located by its
            // stable id and asserted to expose neither an action nor a clickable state.
            require(Toolbar().Descendants("button").Single(element =>
                    (string?)element.Attribute("id") == "toolbar-tool-validation.reset")
                .Attribute("disabled") is not null &&
                Toolbar().Descendants("button").Single(element =>
                    (string?)element.Attribute("id") == "toolbar-tool-validation.reset")
                .Attribute("data-action") is null,
                "CanExecute must react to project C# state without a UI action");
            runtime.InvokeUiAction("editor.command:validation.reset");
            require(module.Calls == 0, "Disabled commands must also reject programmatic actions");

            module.Enabled = true;
            runtime.InvokeUiAction("editor.select-scene");
            runtime.Update(0);
            require(Toolbar().Descendants("button").Single(element =>
                    (string?)element.Attribute("id") == "toolbar-tool-validation.reset")
                .Attribute("disabled") is not null,
                "Clearing selection must disable a selection-dependent command");
            runtime.InvokeUiAction("editor.select-entity:player");
            runtime.Update(0);
            var original = runtime.SelectedEntity!;
            var PositionBeforeCommand = original.Position;
            var RevisionBeforeCommand = runtime.DocumentRevision;
            runtime.InvokeUiAction("editor.command:validation.reset");
            require(module.Calls == 1 && runtime.IsDirty && original.Position == WorldVector3.Zero &&
                Text["position"] == "X 0   Y 0   Z 0",
                "The callback must edit the current world, refresh Inspector, and mark edits dirty");
            require(runtime.DocumentRevision == RevisionBeforeCommand + 1,
                "An extension command commits one Authoring revision");
            runtime.InvokeUiAction("editor.undo");
            require(original.Position == PositionBeforeCommand,
                "Extension entity edits participate in shared Undo");
            runtime.InvokeUiAction("editor.redo");
            require(original.Position == WorldVector3.Zero,
                "Extension entity edits participate in shared Redo");

            runtime.InvokeUiAction("editor.play");
            runtime.Update(0);
            runtime.InvokeUiAction("editor.command:validation.reset");
            require(module.Calls == 1, "CanExecute must be enforced while the editor is playing");
            runtime.InvokeUiAction("editor.stop");
            var restored = runtime.SelectedEntity!;
            require(ReferenceEquals(original, restored) && runtime.IsDirty,
                "Stop must restore simulation transforms without replacing the Authoring document");
            runtime.CommandContext.EditSelectedEntity(Entity => Entity.Position = new WorldVector3(7, 8, 9));
            runtime.InvokeUiAction("editor.command:validation.reset");
            require(module.Calls == 2 && restored.Position == WorldVector3.Zero,
                "Command context must keep resolving the Authoring world after Stop");

            var duplicateRejected = false;
            try { runtime.Commands.Register(new EditorCommand("validation.reset", "Duplicate", _ => { })); }
            catch (InvalidOperationException) { duplicateRejected = true; }
            require(duplicateRejected, "Duplicate command ids must not replace an existing callback");

            using var earlier = runtime.Commands.Register(new EditorCommand("validation.first", "First", _ => { }));
            using var earlierButton = runtime.Toolbar.RegisterTool(new EditorToolbarTool(
                "validation.first", "project-test", "First", ["validation.first"], -1));
            using var dropdown = runtime.Toolbar.RegisterTool(new EditorToolbarTool(
                "validation.dropdown", "project-test", "Validation Actions",
                ["validation.first", "validation.reset"], 50));
            runtime.Update(0);
            var projectButtons = Toolbar().Descendants().Single(element =>
                (string?)element.Attribute("data-category") == "project-test").Descendants("button");
            require((string?)projectButtons.First().Attribute("data-action") ==
                "editor.command:validation.first", "Toolbar order must apply within a category");
            var dropdownButton = Toolbar().Descendants("button").Single(element =>
                (string?)element.Attribute("data-popup-id") == "toolbar-popup-validation.dropdown");
            require(dropdownButton.Parent!.Descendants("button").Count() == 3 &&
                dropdownButton.Parent.Descendants("button").Skip(1).All(element =>
                    ((string?)element.Attribute("data-action"))?.StartsWith(
                        "editor.command:validation.", StringComparison.Ordinal) == true),
                "A toolbar tool with multiple commands must render a dropdown menu");

            registration.Dispose();
            registration.Dispose();
            runtime.Update(0);
            runtime.InvokeUiAction("editor.command:validation.reset");
            require(module.ShutdownCalls == 1 && module.Calls == 2 &&
                !Toolbar().Descendants("button").Any(element =>
                    (string?)element.Attribute("data-action") == "editor.command:validation.reset"),
                "Unloading an extension must remove its UI and callback exactly once");

            using var old = runtime.Commands.Register(new EditorCommand("validation.replace", "Old", _ => { }));
            runtime.Commands.Remove("validation.replace");
            using var replacement = runtime.Commands.Register(new EditorCommand("validation.replace", "New", _ => { }));
            old.Dispose();
            require(runtime.Commands.Commands.Any(command => command.Label == "New"),
                "An old registration handle must not remove a replacement command");

            using var badCondition = runtime.Commands.Register(new EditorCommand("validation.condition", "Condition", _ => { },
                _ => throw new InvalidOperationException("Expected validation predicate failure")));
            using var badCategory = runtime.Toolbar.RegisterCategory(
                new EditorToolbarCategory("validation-errors", 900));
            using var badButton = runtime.Toolbar.RegisterTool(new EditorToolbarTool(
                "validation.condition", "validation-errors", "Condition", ["validation.condition"]));
            using var badCallback = runtime.Commands.Register(new EditorCommand("validation.failure", "Failure",
                _ => throw new InvalidOperationException("Expected validation callback failure")));
            runtime.Update(0);
            runtime.InvokeUiAction("editor.command:validation.failure");
            runtime.InvokeUiAction("editor.select-scene");
            require(Toolbar().Descendants("button").Any(element =>
                    element.Attribute("disabled") is not null),
                "A throwing project predicate or command must not break subsequent editor actions");

            var failingModule = new TransformExtension { FailStartup = true };
            var startupRejected = false;
            try { runtime.RegisterExtension(failingModule); }
            catch (InvalidOperationException) { startupRejected = true; }
            require(startupRejected && failingModule.ShutdownCalls == 1 &&
                runtime.Commands.Commands.All(command => command.Id != "validation.reset"),
                "A failed module startup must call Shutdown to release partial registrations");

            VerifyPublicSurfaceHidesEditorRuntime(require);
            VerifyDecoupledDomainServices(runtime, require);

            runtime.RegisterExtension(new TransformExtension());
            runtime.Shutdown();
            using var snapshot = JsonDocument.Parse(runtime.DescribeEditorJson());
            require(_toolbar.Length == 0 &&
                ViewportOverlaysMarkup.Length == 0 &&
                snapshot.RootElement.GetProperty("extensions").GetProperty("commands").GetArrayLength() == 0,
                "Editor shutdown must release module callbacks and clear the extension Toolbar and overlays");
        }
        finally { runtime.Shutdown(); }
    }

    private static void VerifyPublicSurfaceHidesEditorRuntime(Action<bool, string> Require)
    {
        Type[] PublicContextTypes =
        [
            typeof(EditorModuleContext),
            typeof(EditorContext),
            typeof(EditorCommandContext),
            typeof(EditorAssetOpenContext),
        ];
        const BindingFlags PublicFlags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
        foreach (var ContextType in PublicContextTypes)
        {
            var ExposedProperty = ContextType.GetProperties(PublicFlags)
                .FirstOrDefault(Property => Property.PropertyType == typeof(EditorRuntime));
            var ExposedField = ContextType.GetFields(PublicFlags)
                .FirstOrDefault(Field => Field.FieldType == typeof(EditorRuntime));
            Require(
                ExposedProperty is null && ExposedField is null,
                $"Public surface of {ContextType.Name} must not expose EditorRuntime");
        }
    }

    private static void VerifyDecoupledDomainServices(EditorRuntime Runtime, Action<bool, string> Require)
    {
        var ServiceExt = new DomainServicesExtension();
        var DomainReg = Runtime.RegisterExtension(ServiceExt);
        Runtime.Update(0.016f);

        var Context = Runtime.Context;
        var Created = Context.WorldAuthoring.CreateEntity("DomainServiceEntity");
        Require(Created["success"]?.GetValue<bool>() == true,
            "IWorldAuthoringService.CreateEntity must succeed in authoring mode");
        var CreatedId = Context.SelectionService.SelectedEntityId;
        Require(!string.IsNullOrEmpty(CreatedId),
            "Creating an entity via IWorldAuthoringService updates selection");

        var Added = Context.WorldAuthoring.AddComponent(CreatedId!, "engine.directional-light");
        Require(Added["success"]?.GetValue<bool>() == true,
            "IWorldAuthoringService.AddComponent must attach a built-in component");
        var LightCompId = Context.SelectionService.SelectedEntity!.Components
            .First(Item => Item.TypeId == "engine.directional-light").ComponentId;
        var Patched = Context.WorldAuthoring.PatchComponent(
            CreatedId!,
            LightCompId,
            new JsonObject
            {
                ["Intensity"] = 2.5,
            });
        Require(Patched["success"]?.GetValue<bool>() == true,
            "IWorldAuthoringService.PatchComponent must patch component state");
        Require(Context.WorldAuthoring.Undo() && Context.WorldAuthoring.Redo(),
            "IWorldAuthoringService Undo/Redo must revert and replay edits cleanly");

        Context.SelectionService.SelectScene();
        Require(Context.SelectionService.SelectedEntityId is null &&
            Context.SelectionService.Current.Kind == EditorSelectionKind.Scene,
            "IEditorSelectionService.SelectScene must clear entity selection");
        Context.SelectionService.SelectEntity(CreatedId);
        Require(string.Equals(Context.SelectionService.SelectedEntityId, CreatedId, StringComparison.Ordinal),
            "IEditorSelectionService.SelectEntity must select the requested entity");

        var SomeAsset = Context.Assets!.Assets.First(Item => Item.Exists);
        Context.SelectionService.SelectAsset(SomeAsset.Id);
        Require(string.Equals(Context.SelectionService.SelectedAsset?.Id, SomeAsset.Id, StringComparison.Ordinal),
            "IEditorSelectionService.SelectAsset must select the requested asset");
        Context.SelectionService.SelectEntity(CreatedId);

        Context.Inspector.RefreshInspector();
        Require(
            ComponentInspectorMarkup.Contains("validation-custom-drawer", StringComparison.Ordinal) &&
            ComponentInspectorMarkup.Contains("validation-component-extension", StringComparison.Ordinal),
            "IEditorInspectorService property drawer and component extension must render in Inspector");

        Require(Context.Dock.IsPaneVisible("validation.domain-pane"),
            "IEditorDockService dynamic pane with DefaultVisible=true must become visible");
        Require(ServiceExt.Pane!.TickCount >= 1,
            "IEditorPaneExtension.Tick must execute during EditorRuntime.Update");
        Context.Dock.HidePane("validation.domain-pane");
        Runtime.Update(0.016f);
        Require(!Context.Dock.IsPaneVisible("validation.domain-pane") && ServiceExt.Pane.ClosedCount == 1,
            "Hiding a dynamic pane must invoke IEditorPaneExtension.OnClosed once");
        Context.Dock.ShowPane("validation.domain-pane");
        Runtime.Update(0.016f);
        Require(Context.Dock.IsPaneVisible("validation.domain-pane"),
            "ShowPane must reopen and activate a dynamic pane");

        var DockSession = new EditorLayoutSession(new EditorLayoutStore().LoadDefault(Runtime.EngineRoot));
        DockSession.RegisterDynamicPane("validation.session-pane", DefaultVisible: true);
        var PersistentSnapshot = DockSession.CreatePersistentSnapshot();
        Require(!DockSession.IsDirty &&
            !EditorLayoutValidator.EnumeratePanes(PersistentSnapshot.MainHost.Root)
                .Contains("validation.session-pane", StringComparer.Ordinal) &&
            !PersistentSnapshot.HiddenPaneIds.Contains("validation.session-pane", StringComparer.Ordinal),
            "Dynamic panes must not dirty or leak into persistent EditorLayout snapshots");
        DockSession.ResetToEngineDefault(new EditorLayoutStore().LoadDefault(Runtime.EngineRoot));
        Require(DockSession.UnregisterDynamicPane("validation.session-pane"),
            "UnregisterDynamicPane must cleanly remove transient dynamic panes");

        Require(
            ViewportOverlaysMarkup.Contains("extOverlayCanvas-validation.domain-overlay", StringComparison.Ordinal),
            "Visible IViewportOverlayExtension must emit a dedicated viewport canvas overlay");
        ServiceExt.Overlay!.VisibleFlag = false;
        Runtime.Update(0.016f);
        Require(ViewportOverlaysMarkup.Length == 0,
            "Hiding IViewportOverlayExtension must remove its overlay canvas element completely");
        ServiceExt.Overlay.VisibleFlag = true;
        Runtime.Update(0.016f);
        Require(
            ViewportOverlaysMarkup.Contains("extOverlayCanvas-validation.domain-overlay", StringComparison.Ordinal),
            "Re-enabling IViewportOverlayExtension must restore its overlay canvas");

        Require(Context.Play.State == EditorPlayState.Stopped && Context.Play.CanPlay,
            "IEditorPlayService must report initial Stopped state");
        Context.Play.Play();
        Require(Context.Play.State == EditorPlayState.Playing,
            "IEditorPlayService.Play must enter Playing state");
        Context.Play.Pause();
        Require(Context.Play.State == EditorPlayState.Paused,
            "IEditorPlayService.Pause must enter Paused state");
        Context.Play.Step();
        Context.Play.Stop();
        Require(Context.Play.State == EditorPlayState.Stopped,
            "IEditorPlayService.Stop must restore Stopped state");

        DomainReg.Dispose();
        Runtime.Update(0.016f);
        Context.SelectionService.SelectEntity(CreatedId);
        Context.Inspector.RefreshInspector();
        Require(
            !Context.Dock.IsPaneVisible("validation.domain-pane") &&
            ViewportOverlaysMarkup.Length == 0 &&
            !ComponentInspectorMarkup.Contains("validation-custom-drawer", StringComparison.Ordinal) &&
            !ComponentInspectorMarkup.Contains("validation-component-extension", StringComparison.Ordinal),
            "Disposing a domain-services extension must clean up panes, overlays, drawers, and component inspector extensions");
    }

    private sealed class DomainServicesExtension : IEditorExtension
    {
        private readonly List<IDisposable> Handles = new();

        public ValidationPane? Pane
        {
            get;
            private set;
        }

        public ValidationOverlay? Overlay
        {
            get;
            private set;
        }

        public void Startup(EditorContext Context)
        {
            Pane = new ValidationPane();
            Overlay = new ValidationOverlay();
            Handles.Add(Context.Dock.RegisterPane(Pane));
            Handles.Add(Context.ViewportOverlays.RegisterOverlay(Overlay));
            Handles.Add(Context.Inspector.RegisterPropertyDrawer(new ValidationPropertyDrawer()));
            Handles.Add(Context.Inspector.RegisterComponentExtension(new ValidationComponentInspectorExtension()));
        }

        public void Shutdown()
        {
            for (var Index = Handles.Count - 1; Index >= 0; Index--)
            {
                Handles[Index].Dispose();
            }
            Handles.Clear();
        }
    }

    private sealed class ValidationPane : IEditorPaneExtension
    {
        public int TickCount
        {
            get;
            private set;
        }

        public int ClosedCount
        {
            get;
            private set;
        }

        public string PaneId
        {
            get
            {
                return "validation.domain-pane";
            }
        }

        public string Title
        {
            get
            {
                return "Validation Domain Pane";
            }
        }

        public bool DefaultVisible
        {
            get
            {
                return true;
            }
        }

        public UiWidget BuildRoot(EditorPaneContext Context)
        {
            var Root = new VerticalStackWidget
            {
                Id = "validation-domain-pane-root",
            };
            Root.AddChild(new TextWidget
            {
                Id = "validation-domain-pane-label",
                Text = "Domain Pane Ready",
            });
            return Root;
        }

        public void Tick(EditorPaneContext Context, float DeltaSeconds)
        {
            TickCount++;
        }

        public void OnClosed(EditorPaneContext Context)
        {
            ClosedCount++;
        }
    }

    private sealed class ValidationOverlay : IViewportOverlayExtension
    {
        public bool VisibleFlag
        {
            get;
            set;
        } = true;

        public string Id
        {
            get
            {
                return "validation.domain-overlay";
            }
        }

        public EditorViewportOverlayAnchor Anchor
        {
            get
            {
                return EditorViewportOverlayAnchor.BottomRight;
            }
        }

        public int Width
        {
            get
            {
                return 180;
            }
        }

        public int Height
        {
            get
            {
                return 64;
            }
        }

        public bool IsVisible(EditorViewportOverlayContext Context)
        {
            return VisibleFlag;
        }

        public UiWidget BuildRoot(EditorViewportOverlayContext Context)
        {
            return new TextWidget
            {
                Id = "validation-overlay-text",
                Text = "Overlay HUD",
            };
        }
    }

    private sealed class ValidationPropertyDrawer : IPropertyDrawer
    {
        public int Order
        {
            get
            {
                return -10;
            }
        }

        public bool CanHandle(PropertyNodeDescriptor Node)
        {
            return string.Equals(Node.JsonName, "Intensity", StringComparison.Ordinal);
        }

        public string BuildMarkup(PropertyDrawerContext Context)
        {
            return "<div class=\"validation-custom-drawer\">Custom Drawer</div>" + Context.RenderDefault();
        }

        public bool TryHandleAction(PropertyNodeDescriptor Node, string Action)
        {
            return false;
        }
    }

    private sealed class ValidationComponentInspectorExtension : IComponentInspectorExtension
    {
        public string TargetComponentTypeId
        {
            get
            {
                return "engine.transform";
            }
        }

        public string BuildInspectorMarkup(ComponentInspectorContext Context)
        {
            return "<div class=\"validation-component-extension\">Transform Extension</div>";
        }

        public bool TryHandleAction(ComponentInspectorContext Context, string Action)
        {
            return false;
        }
    }

    private sealed class TransformExtension : IEditorExtension
    {
        private IDisposable? _command, _category, _button;
        public bool Enabled = true;
        public bool FailStartup;
        public int Calls, ShutdownCalls;

        public void Startup(EditorContext context)
        {
            _command = context.Commands.Register(new EditorCommand("validation.reset", "Reset <&>\"",
                command =>
                {
                    Calls++;
                    command.EditSelectedEntity(Entity => Entity.Position = WorldVector3.Zero);
                },
                command => Enabled && command.SelectedEntity is not null &&
                    command.PlayState == EditorPlayState.Stopped,
                "Reset <selected> & transform"));
            if (FailStartup) throw new InvalidOperationException("Expected validation startup failure");
            _category = context.Toolbar.RegisterCategory(new EditorToolbarCategory("project-test", 700));
            _button = context.Toolbar.RegisterTool(new EditorToolbarTool(
                "validation.reset", "project-test", "Reset <&>\"",
                ["validation.reset"], 10, "Reset <selected> & transform"));
        }

        public void Shutdown()
        {
            ShutdownCalls++;
            _button?.Dispose();
            _category?.Dispose();
            _command?.Dispose();
        }
    }
}
