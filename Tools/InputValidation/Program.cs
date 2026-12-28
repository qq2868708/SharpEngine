using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SharpEngine.Input;
using SharpEngine.Interop;
using System.Text.Json;
using SharpEngine.Assets;
using SharpEngine.Host;

var root = Path.GetFullPath(args.Length > 0 ? args[0] : ".");
var assertions = 0;
void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
    assertions++;
}

var engineRuntime = InputRuntimeService.Load(AssetRegistry.Load(root));
Check(engineRuntime.Actions.Where(value => value.Id.Contains("/editor.")).Select(value => value.Id).SequenceEqual(new[]
{
    "engine://input/actions/editor.build-project-code",
    "engine://input/actions/editor.delete",
    "engine://input/actions/editor.duplicate",
    "engine://input/actions/editor.focus-selected",
    "engine://input/actions/editor.play-pause",
    "engine://input/actions/editor.quick-open-asset",
    "engine://input/actions/editor.redo",
    "engine://input/actions/editor.save",
    "engine://input/actions/editor.step",
    "engine://input/actions/editor.stop",
    "engine://input/actions/editor.tool-move",
    "engine://input/actions/editor.tool-rotate",
    "engine://input/actions/editor.tool-scale",
    "engine://input/actions/editor.undo",
}), "Engine InputActions must load in deterministic ID order");
Check(engineRuntime.MappingContexts.Single(value => value.Id == "engine://input/contexts/editor").Bindings.Count == 16,
    "Engine InputMappingContext must load its validated bindings");
Check(engineRuntime.MappingContexts.Single(value => value.Id == "engine://input/contexts/editor")
        .Bindings.Any(binding => binding.ActionId == "engine://input/actions/editor.quick-open-asset" &&
            binding.Control == "Keyboard/P" && binding.ExactModifiers &&
            binding.Modifiers.SequenceEqual(["Keyboard/Control"])),
    "Ctrl+P must be declared as the Editor Quick Open Asset shortcut");
Check(engineRuntime.MappingContexts.Single(value => value.Id == "engine://input/contexts/editor")
        .Bindings.Any(binding => binding.ActionId == "engine://input/actions/editor.save" &&
            binding.Control == "Keyboard/S" && binding.ExactModifiers &&
            binding.Modifiers.SequenceEqual(["Keyboard/Control"])),
    "Ctrl+S must be declared as the Editor Save shortcut");
var undoEvents = new List<InputActionEvent>();
var redoEvents = new List<InputActionEvent>();
var PlayEvents = new List<InputActionEvent>();
using var undoHandler = engineRuntime.BindAction(InputRoute.Editor,
    "engine://input/actions/editor.undo", 0, value =>
    {
        undoEvents.Add(value);
        return true;
    });
using var redoHandler = engineRuntime.BindAction(InputRoute.Editor,
    "engine://input/actions/editor.redo", 0, value =>
    {
        redoEvents.Add(value);
        return true;
    });
using var PlayHandler = engineRuntime.BindAction(InputRoute.Editor,
    "engine://input/actions/editor.play-pause", 0, Value =>
    {
        PlayEvents.Add(Value);
        return true;
    });
engineRuntime.ProcessNative("main", NativeInputEventKind.KeyDown, 0x11,
    0, 0, 0, 0, 0, false, false);
engineRuntime.ProcessNative("main", NativeInputEventKind.KeyDown, 0x10,
    0, 0, 0, 0, 3, false, false);
engineRuntime.ProcessNative("main", NativeInputEventKind.KeyDown, 'Z',
    0, 0, 0, 0, 3, false, false);
Check(redoEvents.Any(value => value.Phase == InputActionPhase.Performed) &&
    undoEvents.Count == 0,
    "Exact modifiers must route Ctrl+Shift+Z to Redo without also firing Undo");
engineRuntime.ProcessNative("main", NativeInputEventKind.KeyUp, 'Z',
    0, 0, 0, 0, 0, false, false);
engineRuntime.ProcessNative("main", NativeInputEventKind.KeyUp, 0x10,
    0, 0, 0, 0, 0, false, false);
engineRuntime.ProcessNative("main", NativeInputEventKind.KeyUp, 0x11,
    0, 0, 0, 0, 0, false, false);
engineRuntime.ProcessNative("main", NativeInputEventKind.KeyDown, 0x74,
    0, 0, 0, 0, 0, false, true);
Check(PlayEvents.Any(Value => Value.Phase == InputActionPhase.Performed),
    "F5 must route to the editor Play/Pause action while the viewport is focused");
engineRuntime.ProcessNative("main", NativeInputEventKind.KeyUp, 0x74,
    0, 0, 0, 0, 0, false, true);
var UndoCount = undoEvents.Count;
engineRuntime.ProcessNative("main", NativeInputEventKind.KeyDown, 'Z',
    0, 0, 0, 0, 1, false, false);
Check(undoEvents.Count > UndoCount &&
    undoEvents[^1].Phase == InputActionPhase.Performed,
    "RmlUi Ctrl modifier bit must route Ctrl+Z to the editor Undo action");
engineRuntime.ProcessNative("main", NativeInputEventKind.KeyUp, 'Z',
    0, 0, 0, 0, 1, false, false);
var UndoAfterCtrlRelease = undoEvents.Count;
engineRuntime.ProcessNative("main", NativeInputEventKind.KeyDown, 'Z',
    0, 0, 0, 0, 2, false, false);
Check(undoEvents.Count == UndoAfterCtrlRelease,
    "Shift+Z must not satisfy the editor Ctrl+Z binding");
engineRuntime.ProcessNative("main", NativeInputEventKind.KeyUp, 'Z',
    0, 0, 0, 0, 2, false, false);
var UiHandledPlayCount = PlayEvents.Count;
engineRuntime.ProcessNative("main", NativeInputEventKind.KeyDown, 0x74,
    0, 0, 0, 0, 0, true, false);
Check(PlayEvents.Count > UiHandledPlayCount &&
    PlayEvents[^1].Phase == InputActionPhase.Performed,
    "Editor shortcuts must keep working while RmlUi owns the key");
engineRuntime.ProcessNative("main", NativeInputEventKind.KeyUp, 0x74,
    0, 0, 0, 0, 0, true, false);

// Shortcut scopes are part of the Editor route: the focused host's handler runs first
// and stops the gesture; declining lets the same action bubble to the global layer.
var scopeActions = new[]
{
    new InputActionDefinition(1, "project://input/actions/scope.save",
        InputActionValueType.Button, false),
};
var scopeContexts = new[]
{
    new InputMappingContextDefinition(1, "project://input/contexts/scope.editor",
        InputRoute.Editor, 1000, true, new[]
        {
            new InputBindingDefinition("project://input/actions/scope.save", "Keyboard/S",
                1, 0, new[] { "Keyboard/Control" }, true),
        }),
};
var scoped = InputRuntimeService.CreateForValidation(scopeActions, scopeContexts);
var scopeOrder = new List<string>();
var ScopedAction = "project://input/actions/scope.save";
using var scopedGlobal = scoped.BindAction(InputRoute.Editor, ScopedAction, 0, value =>
{
    if (value.Phase == InputActionPhase.Performed) scopeOrder.Add("global:" + value.HostId);
    return true;
});
var ScopeConsumes = true;
using var scopedFocus = scoped.BindAction(InputRoute.Editor, ScopedAction, 1000, value =>
{
    if (value.HostId != "asset-editor-a" || value.Phase != InputActionPhase.Performed)
    {
        return false;
    }
    scopeOrder.Add("scope");
    return ScopeConsumes;
});
void PressCtrlS(string Host)
{
    scoped.ProcessNative(Host, NativeInputEventKind.KeyDown, 'S', 0, 0, 0, 0, 1, false, true);
    scoped.ProcessNative(Host, NativeInputEventKind.KeyUp, 'S', 0, 0, 0, 0, 1, false, true);
}
PressCtrlS("asset-editor-a");
Check(scopeOrder.SequenceEqual(new[] { "scope" }),
    "The focused host scope must consume the shortcut before the global layer");
scopeOrder.Clear();
PressCtrlS("main");
Check(scopeOrder.SequenceEqual(new[] { "global:main" }),
    "A key event from another host must bubble to the global editor layer");
scopeOrder.Clear();
ScopeConsumes = false;
PressCtrlS("asset-editor-a");
Check(scopeOrder.SequenceEqual(new[] { "scope", "global:asset-editor-a" }),
    "A scope that declines must let the same action bubble to the global layer");

var actions = new[]
{
    new InputActionDefinition(1, "project://input/actions/ui.confirm",
        InputActionValueType.Button, false),
    new InputActionDefinition(1, "project://input/actions/gameplay.primary",
        InputActionValueType.Button, false),
    new InputActionDefinition(1, "project://input/actions/gameplay.move",
        InputActionValueType.Axis2D, true),
    new InputActionDefinition(1, "project://input/actions/gameplay.look",
        InputActionValueType.Axis2D, false),
};
var contexts = new[]
{
    new InputMappingContextDefinition(1, "project://input/contexts/ui",
        InputRoute.RuntimeUi, 100, true, new[]
        {
            new InputBindingDefinition("project://input/actions/ui.confirm",
                "Keyboard/Space", 1, 0, Array.Empty<string>(), false),
        }),
    new InputMappingContextDefinition(1, "project://input/contexts/gameplay",
        InputRoute.Gameplay, 0, true, new[]
        {
            new InputBindingDefinition("project://input/actions/gameplay.primary",
                "Keyboard/Space", 1, 0, Array.Empty<string>(), false),
            new InputBindingDefinition("project://input/actions/gameplay.move",
                "Keyboard/W", 0, 1, Array.Empty<string>(), false),
            new InputBindingDefinition("project://input/actions/gameplay.move",
                "Keyboard/D", 1, 0, Array.Empty<string>(), false),
            new InputBindingDefinition("project://input/actions/gameplay.look",
                "Mouse/Delta", 1, 1, Array.Empty<string>(), false),
        }),
};

var input = InputRuntimeService.CreateForValidation(actions, contexts);
input.SetRouteEnabled(InputRoute.RuntimeUi, true);
input.SetRouteEnabled(InputRoute.Gameplay, true);
var uiEvents = new List<InputActionEvent>();
var gameplayEvents = new List<InputActionEvent>();
using var uiHandler = input.BindAction(InputRoute.RuntimeUi,
    "project://input/actions/ui.confirm", 0, value =>
    {
        uiEvents.Add(value);
        return true;
    });
using var gameplayHandler = input.BindAction(InputRoute.Gameplay,
    "project://input/actions/gameplay.primary", 0, value =>
    {
        gameplayEvents.Add(value);
        return true;
    });

var consumed = input.ProcessNative("main", NativeInputEventKind.KeyDown, 0x20,
    0, 0, 0, 0, 0, false, true);
Check(consumed && uiEvents.Any(value => value.Phase == InputActionPhase.Performed) &&
    gameplayEvents.Count == 0,
    "Runtime UI must consume a semantic action before Gameplay sees it");
input.ProcessNative("main", NativeInputEventKind.KeyUp, 0x20,
    0, 0, 0, 0, 0, false, false);

uiHandler.Dispose();
input.ProcessNative("main", NativeInputEventKind.KeyDown, 0x20,
    0, 0, 0, 0, 0, false, true);
Check(gameplayEvents.Any(value => value.Phase == InputActionPhase.Performed),
    "An unhandled Runtime UI action must pass through to Gameplay");
input.ProcessNative("main", NativeInputEventKind.KeyUp, 0x20,
    0, 0, 0, 0, 0, false, false);
var beforeSuppressed = gameplayEvents.Count;
input.ProcessNative("main", NativeInputEventKind.KeyDown, 0x20,
    0, 0, 0, 0, 0, true, false);
input.ProcessNative("main", NativeInputEventKind.KeyUp, 0x20,
    0, 0, 0, 0, 0, true, false);
Check(gameplayEvents.Count == beforeSuppressed,
    "A raw event consumed by RmlUi must not create a Gameplay action");
var lookEvents = new List<InputActionEvent>();
using var lookHandler = input.BindAction(InputRoute.Gameplay,
    "project://input/actions/gameplay.look", 0, value =>
    {
        lookEvents.Add(value);
        return true;
    });
input.ProcessNative("main", NativeInputEventKind.PointerMove, 0,
    20, 30, 4, -3, 0, true, false);
Check(lookEvents.Count == 0,
    "RmlUi consumption must also suppress transient mouse axes");

var moveEvents = new List<InputActionEvent>();
using var moveHandler = input.BindAction(InputRoute.Gameplay,
    "project://input/actions/gameplay.move", 0, value =>
    {
        moveEvents.Add(value);
        return true;
    });
input.ProcessNative("main", NativeInputEventKind.KeyDown, 'W',
    0, 0, 0, 0, 0, false, true);
input.ProcessNative("main", NativeInputEventKind.KeyDown, 'D',
    0, 0, 0, 0, 0, false, true);
Check(moveEvents.Last(value => value.Phase == InputActionPhase.Performed).Value ==
    new InputActionValue(1, 1), "Axis2D bindings must combine deterministically");
input.AdvanceFrame(1f / 60f);
Check(moveEvents[^1].Phase == InputActionPhase.Performed && moveEvents[^1].FrameId == 1,
    "Continuous actions must perform on each engine frame");
input.ProcessNative("main", NativeInputEventKind.FocusLost, 0,
    0, 0, 0, 0, 0, true, false);
Check(moveEvents.Any(value => value.Phase == InputActionPhase.Canceled),
    "Focus loss must cancel active actions and clear held controls");
Check(moveEvents.All(value => value.DeviceId == "keyboard:0"),
    "Keyboard action events must carry a stable device ID");

input.ProcessNative("main", NativeInputEventKind.KeyDown, 'W', 0, 0, 0, 0, 0, false, true);
input.SetRouteEnabled(InputRoute.Gameplay, false);
Check(moveEvents[^1].Phase == InputActionPhase.Canceled, "Pause must cancel active movement");
var pausedCount = moveEvents.Count;
input.SetRouteEnabled(InputRoute.Gameplay, true);
input.AdvanceFrame(0);
Check(moveEvents.Count == pausedCount, "Resume must not resurrect the old held action");
input.ProcessNative("main", NativeInputEventKind.KeyUp, 'W', 0, 0, 0, 0, 0, false, true);
input.ProcessNative("main", NativeInputEventKind.PointerMove, 0, 20, 30, 12, -9, 0, false, true);
Check(lookEvents.Single(value => value.Phase == InputActionPhase.Performed).Value ==
    new InputActionValue(12, -9), "Mouse deltas must retain their full magnitude");
Check(lookEvents[^1].Phase == InputActionPhase.Canceled, "Impulse axes must return to neutral");

var prioritized = InputRuntimeService.CreateForValidation(actions, new[]
{
    contexts[1] with { Id = "project://input/contexts/high", Priority = 100, ActivateByDefault = false },
    contexts[1] with { Id = "project://input/contexts/low", Priority = 0 },
});
prioritized.SetRouteEnabled(InputRoute.Gameplay, true);
var contextEvents = new List<InputActionEvent>();
using var priorityHandler = prioritized.BindAction(InputRoute.Gameplay,
    "project://input/actions/gameplay.primary", 0, value => { contextEvents.Add(value); return true; });
using var activeHigh = prioritized.ActivateContext("project://input/contexts/high");
prioritized.ProcessNative("main", NativeInputEventKind.KeyDown, 0x20, 0, 0, 0, 0, 0, false, true);
Check(contextEvents.All(value => value.ContextId.EndsWith("/high")),
    "Consumption must block lower priority contexts in the same domain");
activeHigh.Dispose();
Check(contextEvents[^1].Phase == InputActionPhase.Canceled,
    "Removing the active context must cancel its action");
prioritized.ProcessNative("main", NativeInputEventKind.KeyUp, 0x20, 0, 0, 0, 0, 0, false, true);
prioritized.ProcessNative("main", NativeInputEventKind.KeyDown, 0x20, 0, 0, 0, 0, 0, false, true);
Check(contextEvents[^1].ContextId.EndsWith("/low"), "The next press must reach the remaining context");

using var snapshot = JsonDocument.Parse(input.DescribeJson());
var snapshotRoot = snapshot.RootElement;
Check(snapshotRoot.GetProperty("schemaVersion").GetInt32() == 1 &&
    snapshotRoot.GetProperty("stateRevision").GetUInt64() > 1 &&
    snapshotRoot.GetProperty("recentEvents").GetArrayLength() > 0,
    "Input snapshot must expose version, live revision, and routed history");
Check(snapshotRoot.GetProperty("contexts").EnumerateArray().Select(value =>
        value.GetProperty("id").GetString()).SequenceEqual(contexts.Select(value => value.Id)
        .OrderBy(value => value, StringComparer.Ordinal)),
    "Input snapshot context ordering must be deterministic");

string Replay()
{
    var replay = InputRuntimeService.CreateForValidation(actions, contexts);
    replay.SetRouteEnabled(InputRoute.Gameplay, true);
    replay.ProcessNative("main", NativeInputEventKind.KeyDown, 'W', 0, 0, 0, 0, 0, false, true);
    replay.AdvanceFrame(1f / 60f);
    replay.ProcessNative("main", NativeInputEventKind.KeyUp, 'W', 0, 0, 0, 0, 0, false, true);
    return replay.DescribeJson();
}
Check(Replay() == Replay(), "Identical input and frame sequences must produce identical snapshots");
var temporary = Directory.CreateTempSubdirectory("SharpEngine-InputAssets-");
try
{
    File.WriteAllText(Path.Combine(temporary.FullName, "test.sharpproject"),
        "{\"assets\":{\"manifest\":\"assets.json\"}}");
    File.WriteAllText(Path.Combine(temporary.FullName, "assets.json"),
        "{\"schemaVersion\":2,\"assets\":[{\"id\":\"input/actions/test\",\"type\":\"InputAction\",\"path\":\"test.json\"}]}");
    var valid = "{\"schemaVersion\":1,\"actionId\":\"project://input/actions/test\",\"valueType\":\"Axis2D\",\"continuous\":true}";
    Directory.CreateDirectory(Path.Combine(temporary.FullName, "Content"));
    var path = Path.Combine(temporary.FullName, "Content", "test.json");
    File.WriteAllText(path, valid);
    var loaded = InputRuntimeService.Load(AssetRegistry.Load(root, temporary.FullName));
    Check(loaded.Actions.Single(action => action.Id == "project://input/actions/test").Continuous,
        "Non-default input asset values must survive loading");
    foreach (var invalid in new[] { valid.Replace("\"schemaVersion\":1", "\"schemaVersion\":99"),
                 valid.Replace("\"continuous\":true", "\"continuous\":\"true\""),
                 valid.Replace("\"continuous\":true", "\"continuous\":true,\"typo\":0"),
                 valid.Replace("\"continuous\":true", "\"continuous\":true,\"continuous\":false") })
    {
        File.WriteAllText(path, invalid);
        var rejected = false;
        try { _ = InputRuntimeService.Load(AssetRegistry.Load(root, temporary.FullName)); }
        catch (InvalidDataException exception) { rejected = exception.Message.StartsWith("SEINPUT_"); }
        Check(rejected, "Invalid versions, wrong types, unknown and duplicate fields must fail explicitly");
    }
}
finally { temporary.Delete(true); }

var LiveTemporary = Directory.CreateTempSubdirectory("SharpEngine-InputLiveReload-");
try
{
    var ProjectManifestPath = Path.Combine(LiveTemporary.FullName, "LiveReload.sharpproject");
    var AssetManifestPath = Path.Combine(LiveTemporary.FullName, "Content", "Assets", "assets.json");
    var JumpActionPath = Path.Combine(LiveTemporary.FullName, "Content", "Input", "Actions", "Jump.sinputaction");
    var DashActionPath = Path.Combine(LiveTemporary.FullName, "Content", "Input", "Actions", "Dash.sinputaction");
    var GameplayContextPath = Path.Combine(LiveTemporary.FullName, "Content", "Input", "Contexts", "Gameplay.sinputmappingcontext");
    var ExtraContextPath = Path.Combine(LiveTemporary.FullName, "Content", "Input", "Contexts", "Extra.sinputmappingcontext");
    Directory.CreateDirectory(Path.GetDirectoryName(AssetManifestPath)!);
    Directory.CreateDirectory(Path.GetDirectoryName(JumpActionPath)!);
    Directory.CreateDirectory(Path.GetDirectoryName(GameplayContextPath)!);
    File.WriteAllText(ProjectManifestPath, "{\"schemaVersion\":3,\"projectId\":\"live-reload\",\"assets\":{\"manifest\":\"Content/Assets/assets.json\"}}");

    string ActionJson(string ActionId, string ValueType, bool Continuous)
    {
        return JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            actionId = ActionId,
            valueType = ValueType,
            continuous = Continuous,
        });
    }

    string ContextJson(string ContextId, int Priority, bool ActivateByDefault, string ActionId, string Control)
    {
        return JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            contextId = ContextId,
            route = "Gameplay",
            priority = Priority,
            activateByDefault = ActivateByDefault,
            bindings = new[]
            {
                new
                {
                    action = ActionId,
                    control = Control,
                    scaleX = 1f,
                    scaleY = 0f,
                    modifiers = Array.Empty<string>(),
                    exactModifiers = false,
                },
            },
        });
    }

    void WriteAssetManifest(bool IncludeExtra)
    {
        var Entries = new List<object>
        {
            new { id = "input/actions/jump", type = "InputAction", path = "Input/Actions/Jump.sinputaction" },
            new { id = "input/contexts/gameplay", type = "InputMappingContext", path = "Input/Contexts/Gameplay.sinputmappingcontext" },
        };
        if (IncludeExtra)
        {
            Entries.Add(new { id = "input/actions/dash", type = "InputAction", path = "Input/Actions/Dash.sinputaction" });
            Entries.Add(new { id = "input/contexts/extra", type = "InputMappingContext", path = "Input/Contexts/Extra.sinputmappingcontext" });
        }
        File.WriteAllText(AssetManifestPath, JsonSerializer.Serialize(new
        {
            schemaVersion = 2,
            assets = Entries,
        }));
    }

    File.WriteAllText(JumpActionPath, ActionJson("project://input/actions/jump", "Button", false));
    File.WriteAllText(GameplayContextPath, ContextJson("project://input/contexts/gameplay", 0, true,
        "project://input/actions/jump", "Keyboard/Space"));
    WriteAssetManifest(false);

    var InitialRegistry = AssetRegistry.Load(root, LiveTemporary.FullName, ProjectManifestPath);
    var LiveService = InputRuntimeService.Load(InitialRegistry);
    LiveService.SetRouteEnabled(InputRoute.Gameplay, true);
    var JumpEvents = new List<InputActionEvent>();
    using var JumpHandler = LiveService.BindAction(InputRoute.Gameplay, "project://input/actions/jump", 0,
        Value =>
        {
            JumpEvents.Add(Value);
            return true;
        });
    var ExplicitGameplay = LiveService.ActivateContext("project://input/contexts/gameplay");

    File.WriteAllText(JumpActionPath, ActionJson("project://input/actions/jump", "Button", true));
    File.WriteAllText(GameplayContextPath, ContextJson("project://input/contexts/gameplay", 0, false,
        "project://input/actions/jump", "Keyboard/J"));
    File.WriteAllText(DashActionPath, ActionJson("project://input/actions/dash", "Button", false));
    File.WriteAllText(ExtraContextPath, ContextJson("project://input/contexts/extra", 1, false,
        "project://input/actions/dash", "Keyboard/Shift"));
    WriteAssetManifest(true);

    var UpdatedRegistry = AssetRegistry.Load(root, LiveTemporary.FullName, ProjectManifestPath);
    var Reloaded = LiveService.TryReloadAssets(UpdatedRegistry, out var ReloadError);
    Check(Reloaded && ReloadError.Length == 0,
        $"Live input asset reload must succeed for valid edits and additions: {ReloadError}");
    Check(LiveService.IsContextActive("project://input/contexts/gameplay") &&
        !LiveService.IsContextActive("project://input/contexts/extra"),
        "Removing activateByDefault must preserve explicit context activations without auto-activating new false defaults");

    var DashEvents = new List<InputActionEvent>();
    using var DashHandler = LiveService.BindAction(InputRoute.Gameplay, "project://input/actions/dash", 0,
        Value =>
        {
            DashEvents.Add(Value);
            return true;
        });

    LiveService.ProcessNative("main", NativeInputEventKind.KeyDown, 0x20, 0, 0, 0, 0, 0, false, true);
    LiveService.ProcessNative("main", NativeInputEventKind.KeyUp, 0x20, 0, 0, 0, 0, 0, false, true);
    Check(JumpEvents.Count == 0, "Old Keyboard/Space binding must stop firing immediately after live reload");

    LiveService.ProcessNative("main", NativeInputEventKind.KeyDown, 'J', 0, 0, 0, 0, 0, false, true);
    LiveService.AdvanceFrame(1f / 60f);
    LiveService.ProcessNative("main", NativeInputEventKind.KeyUp, 'J', 0, 0, 0, 0, 0, false, true);
    Check(JumpEvents.Count(Value => Value.Phase == InputActionPhase.Performed) >= 2 &&
        JumpEvents[^1].Phase == InputActionPhase.Canceled,
        "Existing action handlers must immediately observe updated control bindings and continuous flag after reload");

    ExplicitGameplay.Dispose();
    Check(!LiveService.IsContextActive("project://input/contexts/gameplay"),
        "Disposing the remaining explicit activation handle after activateByDefault became false must deactivate the context");

    File.WriteAllText(ExtraContextPath, ContextJson("project://input/contexts/extra", 1, true,
        "project://input/actions/dash", "Keyboard/Shift"));
    var ActivatedRegistry = AssetRegistry.Load(root, LiveTemporary.FullName, ProjectManifestPath);
    Check(LiveService.TryReloadAssets(ActivatedRegistry, out var ActivatedError) && ActivatedError.Length == 0 &&
        LiveService.IsContextActive("project://input/contexts/extra"),
        $"Toggling activateByDefault to true must activate the context on reload: {ActivatedError}");

    File.WriteAllText(JumpActionPath, "{ broken json");
    var BrokenRegistry = AssetRegistry.Load(root, LiveTemporary.FullName, ProjectManifestPath);
    Check(!LiveService.TryReloadAssets(BrokenRegistry, out var BrokenError) && BrokenError.Length > 0,
        "Reloading corrupt input assets must fail with an explicit error");
    Check(LiveService.Actions.Any(Action => Action.Id == "project://input/actions/jump") &&
        LiveService.IsContextActive("project://input/contexts/extra"),
        "Failed input asset reload must atomically retain prior live definitions and activations");

    var DashBefore = DashEvents.Count;
    LiveService.ProcessNative("main", NativeInputEventKind.KeyDown, 0x10, 0, 0, 0, 0, 0, false, true);
    LiveService.ProcessNative("main", NativeInputEventKind.KeyUp, 0x10, 0, 0, 0, 0, 0, false, true);
    Check(DashEvents.Count > DashBefore,
        "Preserved valid context activations and handlers must continue firing after a failed reload");
}
finally
{
    LiveTemporary.Delete(true);
}

// ManagedHostApi v27/v29 ABI size & field-offset checks.
Check(NativeInputWindowAbi.MinimumApiVersion == 27,
    "Native input/window bridge must require ManagedHostApi v27");
Check(Marshal.SizeOf<NativeGamepadState>() == 40 &&
    NativeInputWindowAbi.GamepadStateSize == 40,
    "NativeGamepadState ABI must be exactly 40 bytes");
Check(Marshal.SizeOf<NativeUiRectF>() == 16 &&
    NativeInputWindowAbi.UiRectSize == 16,
    "NativeUiRectF ABI must be exactly 16 bytes");
Check(Unsafe.SizeOf<NativeEngineApiTable>() == 496 &&
    NativeInputWindowAbi.HostApiTableSize == 496,
    "ManagedHostApi v29 ABI must be exactly 496 bytes");
Check(NativeInputWindowAbi.GetGamepadStateOffset == 416 &&
    NativeInputWindowAbi.SetGamepadVibrationOffset == 424 &&
    NativeInputWindowAbi.SetCursorModeOffset == 432 &&
    NativeInputWindowAbi.GetCursorModeOffset == 440 &&
    NativeInputWindowAbi.SetWindowModeOffset == 448 &&
    NativeInputWindowAbi.GetWindowModeOffset == 456,
    "ManagedHostApi v27 function pointer offsets must match native ABI 416..456");
Check(NativeInputWindowAbi.SetWindowCaptionRegionsOffset == 464 &&
    NativeInputWindowAbi.InvokeWindowCommandOffset == 472 &&
    NativeInputWindowAbi.GetWindowClientSizeOffset == 480 &&
    NativeInputWindowAbi.SetUiViewportSlotsOffset == 488,
    "ManagedHostApi v29 function pointer offsets must match native ABI 464..488");

// Headless / Server safety with null native API pointer.
var HeadlessBridge = new NativeInputWindowBridge(nint.Zero);
Check(!HeadlessBridge.IsGamepadApiAvailable &&
    !HeadlessBridge.IsCursorApiAvailable &&
    !HeadlessBridge.IsWindowApiAvailable,
    "Null native API pointer must report all v27 capabilities unavailable");
Check(!HeadlessBridge.TryGetGamepadState(0, out var HeadlessPad) &&
    !HeadlessPad.Connected &&
    !HeadlessBridge.SetGamepadVibration(0, 0.5f, 0.5f) &&
    !HeadlessBridge.SetCursorMode(CursorMode.Locked) &&
    HeadlessBridge.GetCursorMode() == CursorMode.Normal &&
    !HeadlessBridge.SetWindowMode(WindowMode.BorderlessFullscreen) &&
    HeadlessBridge.GetWindowMode() == WindowMode.Windowed,
    "Headless bridge calls must degrade gracefully without throwing");

var HeadlessRuntime = InputRuntimeService.CreateForValidation(actions, contexts);
HeadlessRuntime.AttachNativeBridge(HeadlessBridge);
HeadlessRuntime.SetRouteEnabled(InputRoute.Gameplay, true);
Check(!HeadlessRuntime.SetCursorMode(CursorMode.Hidden) &&
    HeadlessRuntime.CursorMode == CursorMode.Normal &&
    !HeadlessRuntime.SetWindowMode(WindowMode.BorderlessFullscreen) &&
    HeadlessRuntime.WindowMode == WindowMode.Windowed &&
    !HeadlessRuntime.SetGamepadVibration(0, 0.5f, 0.5f),
    "InputRuntimeService with headless bridge must degrade safely and keep default modes");
HeadlessRuntime.AdvanceFrame(1f / 60f);
var HeadlessSnapshot = HeadlessRuntime.CaptureSnapshot();
Check(HeadlessSnapshot.SchemaVersion == 1 &&
    HeadlessSnapshot.CursorMode == CursorMode.Normal &&
    HeadlessSnapshot.WindowMode == WindowMode.Windowed &&
    HeadlessSnapshot.Gamepads.Count == 4 &&
    HeadlessSnapshot.Gamepads.All(Slot => !Slot.Connected),
    "Headless snapshot must expose 4 disconnected gamepad slots and default window/cursor modes");

// Gamepad actions, bindings, automatic bridge polling, cursor/window transitions, and snapshots.
var GamepadActions = new[]
{
    new InputActionDefinition(1, "project://input/actions/pad.jump",
        InputActionValueType.Button, false),
    new InputActionDefinition(1, "project://input/actions/pad.move",
        InputActionValueType.Axis2D, true),
    new InputActionDefinition(1, "project://input/actions/pad.accelerate",
        InputActionValueType.Axis1D, true),
    new InputActionDefinition(1, "project://input/actions/pad.sprint",
        InputActionValueType.Button, false),
};
var GamepadContexts = new[]
{
    new InputMappingContextDefinition(1, "project://input/contexts/pad.gameplay",
        InputRoute.Gameplay, 10, true, new[]
        {
            new InputBindingDefinition("project://input/actions/pad.jump",
                "Gamepad/South", 1f, 0f, Array.Empty<string>(), false),
            new InputBindingDefinition("project://input/actions/pad.move",
                "Gamepad/LeftStick", 1f, 1f, Array.Empty<string>(), false),
            new InputBindingDefinition("project://input/actions/pad.accelerate",
                "Gamepad/RightTrigger", 1f, 0f, Array.Empty<string>(), false),
            new InputBindingDefinition("project://input/actions/pad.sprint",
                "Gamepad/LeftStickButton", 1f, 0f, Array.Empty<string>(), false),
        }),
};

var PadRuntime = InputRuntimeService.CreateForValidation(GamepadActions, GamepadContexts);
var MockBridge = new MockInputWindowBridge();
PadRuntime.AttachNativeBridge(MockBridge);
PadRuntime.SetRouteEnabled(InputRoute.Gameplay, true);

var JumpPadEvents = new List<InputActionEvent>();
var MovePadEvents = new List<InputActionEvent>();
var TriggerPadEvents = new List<InputActionEvent>();
var SprintPadEvents = new List<InputActionEvent>();
using var JumpPadHandler = PadRuntime.BindAction(InputRoute.Gameplay,
    "project://input/actions/pad.jump", 0, Value =>
    {
        JumpPadEvents.Add(Value);
        return true;
    });
using var MovePadHandler = PadRuntime.BindAction(InputRoute.Gameplay,
    "project://input/actions/pad.move", 0, Value =>
    {
        MovePadEvents.Add(Value);
        return true;
    });
using var TriggerPadHandler = PadRuntime.BindAction(InputRoute.Gameplay,
    "project://input/actions/pad.accelerate", 0, Value =>
    {
        TriggerPadEvents.Add(Value);
        return true;
    });
using var SprintPadHandler = PadRuntime.BindAction(InputRoute.Gameplay,
    "project://input/actions/pad.sprint", 0, Value =>
    {
        SprintPadEvents.Add(Value);
        return true;
    });

MockBridge.Slots[0] = new GamepadState(
    0,
    true,
    1,
    (1u << (int)GamepadButton.South) | (1u << (int)GamepadButton.LeftStick),
    0.5f,
    -0.75f,
    0f,
    0f,
    0f,
    0.8f);
PadRuntime.AdvanceFrame(1f / 60f);

Check(PadRuntime.GetGamepadState(0).Connected &&
    PadRuntime.GetGamepadState(0).IsButtonPressed(GamepadButton.South) &&
    PadRuntime.GetGamepadState(0).IsButtonPressed(GamepadButton.LeftStick) &&
    !PadRuntime.GetGamepadState(0).IsButtonPressed(GamepadButton.North) &&
    MathF.Abs(PadRuntime.GetGamepadState(0).GetAxis(GamepadAxis.LeftStickX) - 0.5f) < 0.001f &&
    MathF.Abs(PadRuntime.GetGamepadState(0).GetAxis(GamepadAxis.LeftStickY) - (-0.75f)) < 0.001f &&
    MathF.Abs(PadRuntime.GetGamepadState(0).GetAxis(GamepadAxis.RightTrigger) - 0.8f) < 0.001f,
    "AdvanceFrame must automatically poll connected gamepad state through the native bridge");
Check(JumpPadEvents.Any(Event => Event.Phase == InputActionPhase.Performed &&
        Event.Device == InputDeviceKind.Gamepad &&
        Event.DeviceId == "gamepad:0" &&
        Event.Control == "Gamepad/South"),
    "Gamepad South button must trigger bound Button action with gamepad:0 device ID");
Check(SprintPadEvents.Any(Event => Event.Phase == InputActionPhase.Performed &&
        Event.Control == "Gamepad/LeftStickButton"),
    "Gamepad LeftStickButton must trigger independently of 2D LeftStick axis");
Check(MovePadEvents.Any(Event => Event.Phase == InputActionPhase.Performed &&
        Event.Value == new InputActionValue(0.5f, -0.75f) &&
        Event.Device == InputDeviceKind.Gamepad),
    "Gamepad LeftStick must drive Axis2D actions with both X and Y components");
Check(TriggerPadEvents.Any(Event => Event.Phase == InputActionPhase.Performed &&
        MathF.Abs(Event.Value.X - 0.8f) < 0.001f),
    "Gamepad RightTrigger must drive Axis1D actions");

Check(PadRuntime.SetGamepadVibration(0, 0.6f, 0.3f) &&
    MathF.Abs(MockBridge.LastVibrationLeft - 0.6f) < 0.001f &&
    MathF.Abs(MockBridge.LastVibrationRight - 0.3f) < 0.001f &&
    !PadRuntime.SetGamepadVibration(9, 1f, 1f),
    "Gamepad vibration must forward valid slots and reject out-of-range slots");

// CursorMode and WindowMode transitions + external native state sync.
Check(PadRuntime.SetCursorMode(CursorMode.Hidden) &&
    PadRuntime.CursorMode == CursorMode.Hidden &&
    MockBridge.CurrentCursorMode == CursorMode.Hidden,
    "SetCursorMode(Hidden) must transition runtime and native bridge");
Check(PadRuntime.SetCursorMode(CursorMode.Locked) &&
    PadRuntime.CursorMode == CursorMode.Locked &&
    MockBridge.CurrentCursorMode == CursorMode.Locked,
    "SetCursorMode(Locked) must transition runtime and native bridge");
MockBridge.CurrentCursorMode = CursorMode.Normal;
Check(PadRuntime.SetWindowMode(WindowMode.BorderlessFullscreen) &&
    PadRuntime.WindowMode == WindowMode.BorderlessFullscreen &&
    MockBridge.CurrentWindowMode == WindowMode.BorderlessFullscreen,
    "SetWindowMode(BorderlessFullscreen) must transition runtime and native bridge");
MockBridge.CurrentWindowMode = WindowMode.Windowed;

// Disconnecting gamepad cancels held actions and AdvanceFrame picks up native mode changes.
MockBridge.Slots[0] = GamepadState.Disconnected(0);
PadRuntime.AdvanceFrame(1f / 60f);
Check(!PadRuntime.GetGamepadState(0).Connected &&
    JumpPadEvents[^1].Phase == InputActionPhase.Canceled &&
    MovePadEvents[^1].Phase == InputActionPhase.Canceled &&
    TriggerPadEvents[^1].Phase == InputActionPhase.Canceled,
    "Disconnecting a gamepad must cancel all held gamepad actions");
Check(PadRuntime.CursorMode == CursorMode.Normal &&
    PadRuntime.WindowMode == WindowMode.Windowed,
    "AdvanceFrame must synchronize external native cursor and window mode changes");

// Multi-slot device ID check (slot 1).
MockBridge.Slots[1] = new GamepadState(1, true, 2, 1u << (int)GamepadButton.South, 0f, 0f, 0f, 0f, 0f, 0f);
PadRuntime.AdvanceFrame(1f / 60f);
Check(JumpPadEvents[^1].Phase == InputActionPhase.Performed &&
    JumpPadEvents[^1].DeviceId == "gamepad:1",
    "Secondary gamepad slot must report device ID gamepad:1");

var PadSnapshot = PadRuntime.CaptureSnapshot();
Check(PadSnapshot.SchemaVersion == 1 &&
    PadSnapshot.CursorMode == CursorMode.Normal &&
    PadSnapshot.WindowMode == WindowMode.Windowed &&
    PadSnapshot.Gamepads.Count == 4 &&
    PadSnapshot.Gamepads[1].Connected &&
    PadSnapshot.ActiveContexts.Contains("project://input/contexts/pad.gameplay"),
    "CaptureSnapshot must include live cursor mode, window mode, gamepad slots, and active contexts");

using var PadJson = JsonDocument.Parse(PadRuntime.DescribeJson());
var PadRoot = PadJson.RootElement;
Check(PadRoot.GetProperty("cursorMode").GetString() == "Normal" &&
    PadRoot.GetProperty("windowMode").GetString() == "Windowed" &&
    PadRoot.GetProperty("gamepads").GetArrayLength() == 4 &&
    PadRoot.GetProperty("gamepads")[1].GetProperty("connected").GetBoolean(),
    "DescribeJson must expose cursorMode, windowMode, and 4 gamepad slot descriptors");

// Validate Gamepad/* controls are accepted by serialized InputMappingContext assets.
var ContextDescriptor = new AssetDescriptor
{
    Id = "project://input/contexts/pad.ctx",
    Type = "InputMappingContext",
    Name = "PadCtx",
    RelativePath = "PadCtx.sinputmappingcontext",
    Source = AssetSource.Project,
};
var ParsedContext = InputRuntimeService.ParseMappingContextAsset(
    "{\"schemaVersion\":1,\"contextId\":\"project://input/contexts/pad.ctx\",\"route\":\"Gameplay\",\"priority\":0,\"activateByDefault\":true,\"bindings\":[{\"action\":\"project://input/actions/pad.move\",\"control\":\"Gamepad/LeftStick\",\"scaleX\":1,\"scaleY\":1,\"modifiers\":[],\"exactModifiers\":false}]}",
    ContextDescriptor,
    new[]
    {
        "project://input/actions/pad.move",
    });
Check(ParsedContext.Bindings.Count == 1 &&
    ParsedContext.Bindings[0].Control == "Gamepad/LeftStick",
    "InputMappingContext parser must accept Gamepad/* controls");

Console.WriteLine($"PASS: {assertions} unified input assertions");

sealed class MockInputWindowBridge : INativeInputWindowBridge
{
    public GamepadState[] Slots =
    {
        GamepadState.Disconnected(0),
        GamepadState.Disconnected(1),
        GamepadState.Disconnected(2),
        GamepadState.Disconnected(3),
    };

    public CursorMode CurrentCursorMode = CursorMode.Normal;
    public WindowMode CurrentWindowMode = WindowMode.Windowed;
    public float LastVibrationLeft;
    public float LastVibrationRight;

    public bool IsGamepadApiAvailable
    {
        get
        {
            return true;
        }
    }

    public bool IsCursorApiAvailable
    {
        get
        {
            return true;
        }
    }

    public bool IsWindowApiAvailable
    {
        get
        {
            return true;
        }
    }

    public bool TryGetGamepadState(int UserIndex, out GamepadState State)
    {
        if (UserIndex < 0 || UserIndex >= Slots.Length)
        {
            State = GamepadState.Disconnected(UserIndex);
            return false;
        }
        State = Slots[UserIndex];
        return true;
    }

    public bool SetGamepadVibration(int UserIndex, float LeftMotor, float RightMotor)
    {
        if (UserIndex < 0 || UserIndex >= Slots.Length)
        {
            return false;
        }
        LastVibrationLeft = LeftMotor;
        LastVibrationRight = RightMotor;
        return true;
    }

    public bool SetCursorMode(CursorMode Mode)
    {
        CurrentCursorMode = Mode;
        return true;
    }

    public CursorMode GetCursorMode()
    {
        return CurrentCursorMode;
    }

    public bool SetWindowMode(WindowMode Mode)
    {
        CurrentWindowMode = Mode;
        return true;
    }

    public WindowMode GetWindowMode()
    {
        return CurrentWindowMode;
    }
}


