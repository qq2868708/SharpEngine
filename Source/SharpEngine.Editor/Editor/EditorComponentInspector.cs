using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.Components;
using SharpEngine.Assets;
using SharpEngine.Hosting;
using SharpEngine.SaveGame;
using SharpEngine.World;
using SharpEngine.Worlds;

namespace SharpEngine.Editor;

public sealed partial class EditorRuntime : IComponentRuntime
{
    private RuntimeWorld? _runtimeWorld;
    private WorldDocument? _playAuthoringWorld;
    private string? _playSelection;
    private string _componentMarkup = "";
    private string _componentSearch = "";
    private int _inspectorRefreshVersion = 1;
    private string _lastInspectorError = string.Empty;
    private bool _hadInspectorCustomizations;
    private bool _addComponentOpen, _inspectorEditing;
    private bool ValueEditing;
    private bool ValueRefreshPending;
    private bool ValuePointerCommit;
    private string? _inspectorGesture;
    private ulong _inspectorGestureRevision;
    private readonly HashSet<string> _collapsedFields = [];
    private string? _cameraTransactionGroup;
    private readonly HashSet<string> _collapsedComponents = [];
    public ComponentRegistry? Components => _world?.Registry;
    public RuntimeWorld? RuntimeWorld => _runtimeWorld;
    private ulong ComponentRevision => _runtimeWorld?.Revision ?? _authoring?.DocumentRevision ?? 0;

    internal int InspectorRefreshVersion
    {
        get
        {
            return _inspectorRefreshVersion;
        }
    }

    internal string LastInspectorError
    {
        get
        {
            return _lastInspectorError;
        }
    }

    internal bool IsAddComponentMenuOpen
    {
        get
        {
            return _addComponentOpen;
        }
    }

    internal string ComponentSearchText
    {
        get
        {
            return _componentSearch;
        }
    }

    internal bool IsRuntimePlayContext
    {
        get
        {
            return _runtimeWorld is not null;
        }
    }

    internal ulong CurrentComponentRevision
    {
        get
        {
            return ComponentRevision;
        }
    }

    internal bool IsComponentCollapsed(string ComponentId)
    {
        return _collapsedComponents.Contains(ComponentId);
    }

    internal bool IsFieldCollapsed(string FoldId)
    {
        return _collapsedFields.Contains(FoldId);
    }

    internal void ClearLastInspectorError()
    {
        if (string.IsNullOrEmpty(_lastInspectorError))
        {
            return;
        }
        _lastInspectorError = string.Empty;
        SetText("componentError", string.Empty);
    }

    internal void SetComponentSearchFromRetained(string Search)
    {
        var Next = Search ?? string.Empty;
        if (string.Equals(_componentSearch, Next, StringComparison.Ordinal))
        {
            return;
        }
        _componentSearch = Next;
        RefreshAddComponentMenu();
    }

    internal bool TryCommitInspectorField(
        string ComponentId,
        string Path,
        string ValueKind,
        string RawText,
        out string? ErrorMessage,
        string? TransactionGroupId = null)
    {
        ErrorMessage = null;
        if (_world is null || Components is null)
        {
            ErrorMessage = "World is unavailable";
            SetInspectorError(ErrorMessage);
            return false;
        }
        try
        {
            var Owner = _world.Data.Entities.FirstOrDefault(Entity =>
                Entity.Components.Any(Candidate => Candidate.ComponentId == ComponentId));
            if (Owner is null)
            {
                ErrorMessage = "Target entity is unavailable";
                SetInspectorError(ErrorMessage);
                return false;
            }
            var Component = Owner.Components.FirstOrDefault(Candidate => Candidate.ComponentId == ComponentId);
            if (Component is null)
            {
                ErrorMessage = "Target component is unavailable";
                SetInspectorError(ErrorMessage);
                return false;
            }
            var Segments = Path.Split('/');
            var State = (JsonObject)Component.State.DeepClone();
            JsonNode Cursor = State;
            for (var Index = 0; Index < Segments.Length - 1; Index++)
            {
                var ArrayCursor = Cursor as JsonArray;
                if (ArrayCursor is not null)
                {
                    Cursor = ArrayCursor[int.Parse(Segments[Index], CultureInfo.InvariantCulture)]!;
                }
                else
                {
                    Cursor = Cursor[Segments[Index]]!;
                }
            }
            JsonNode? ParsedValue;
            if (string.Equals(ValueKind, "string", StringComparison.Ordinal))
            {
                ParsedValue = JsonValue.Create(RawText);
            }
            else if (string.Equals(ValueKind, "reference", StringComparison.Ordinal))
            {
                ParsedValue = RawText.Length == 0 ? null : JsonValue.Create(RawText);
            }
            else if (string.Equals(ValueKind, "enum", StringComparison.Ordinal))
            {
                ParsedValue = JsonValue.Create(RawText);
            }
            else
            {
                ParsedValue = JsonNode.Parse(RawText);
            }
            var TargetArray = Cursor as JsonArray;
            if (TargetArray is not null)
            {
                TargetArray[int.Parse(Segments[^1], CultureInfo.InvariantCulture)] = ParsedValue;
            }
            else
            {
                Cursor[Segments[^1]] = ParsedValue;
            }

            var Request = ComponentRequest("patch");
            Request["componentId"] = ComponentId;
            Request["entityId"] = Owner.EntityId;
            Request["state"] = State;
            Request["expectedRevision"] = ComponentRevision;
            if (!string.IsNullOrEmpty(TransactionGroupId))
            {
                Request["transactionGroupId"] = TransactionGroupId;
            }
            var Response = EditComponent(Request);
            if (Response["success"]?.GetValue<bool>() == true)
            {
                ErrorMessage = null;
                return true;
            }
            ErrorMessage = Response["diagnostics"]?[0]?["message"]?.GetValue<string>() ?? "Component edit rejected";
            SetInspectorError(ErrorMessage);
            return false;
        }
        catch (Exception Error)
        {
            ErrorMessage = Error.Message;
            SetInspectorError(ErrorMessage);
            return false;
        }
    }

    internal void SetInspectorError(string Message)
    {
        var Next = Message ?? string.Empty;
        _lastInspectorError = Next;
        _uiText["componentError"] = Next;
        _nativeApi.SetUiText("componentError", Next);
        _inspectorRefreshVersion++;
        BuiltInRetainedTools.SyncInspectorIfVisible();
    }

    internal bool TryValidateComponentRemoval(WorldEntity Entity, ComponentRecord Component, out string? Reason)
    {
        Reason = null;
        if (_world is null || Components is null)
        {
            Reason = "World is unavailable";
            return false;
        }
        try
        {
            var Staging = _world.Data.Clone();
            Staging.RemoveComponent(Components, Entity.Id, Component.ComponentId);
            return true;
        }
        catch (Exception Error)
        {
            Reason = Error.Message;
            return false;
        }
    }

    internal IReadOnlyList<InspectorAddComponentCandidate> BuildAddComponentCandidates(WorldEntity Entity)
    {
        if (Components is null)
        {
            return Array.Empty<InspectorAddComponentCandidate>();
        }
        var Result = new List<InspectorAddComponentCandidate>();
        var ExistingTypes = Entity.Components.Select(Item => Item.TypeId).ToArray();
        foreach (var Type in Components.Types.OrderBy(Candidate => Candidate.MenuPath, StringComparer.Ordinal))
        {
            var SearchBlob = Type.MenuPath + Type.DisplayName + Type.ModuleId + Type.RuntimeType.FullName;
            if (Type.TypeId == "engine.transform" ||
                !SearchBlob.Contains(_componentSearch, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            string? Reason = null;
            var Dependencies = string.Empty;
            try
            {
                Dependencies = string.Join(", ",
                    Components.Addition(Type.TypeId, ExistingTypes)
                        .Where(Dependency => Dependency.TypeId != Type.TypeId)
                        .Select(Dependency => Dependency.DisplayName));
            }
            catch (Exception Error)
            {
                Reason = Error.Message;
            }
            Result.Add(new InspectorAddComponentCandidate(
                Type.TypeId,
                Type.MenuPath,
                Type.ModuleId,
                Dependencies,
                Reason));
        }
        return Result;
    }

    internal IReadOnlyList<(string Id, string Label)> BuildChoiceOrReferenceOptions(Type ValueType, bool IsReference)
    {
        var Options = new List<(string Id, string Label)>();
        if (ValueType.IsEnum)
        {
            foreach (var Name in Enum.GetNames(ValueType))
            {
                Options.Add((Name, Name));
            }
            return Options;
        }
        if (!IsReference)
        {
            return Options;
        }
        Options.Add((string.Empty, "None"));
        if (ValueType == typeof(SharpEntity))
        {
            if (_world is not null)
            {
                foreach (var Entity in _world.Entities)
                {
                    Options.Add((Entity.Id, Entity.Name));
                }
            }
            return Options;
        }
        if (typeof(SharpComponent).IsAssignableFrom(ValueType))
        {
            if (_world is not null && Components is not null)
            {
                foreach (var Entity in _world.Data.Entities)
                {
                    foreach (var Candidate in Entity.Components)
                    {
                        var Descriptor = Components.Find(Candidate.TypeId);
                        if (Descriptor is not null && ValueType.IsAssignableFrom(Descriptor.RuntimeType))
                        {
                            Options.Add((Candidate.ComponentId, Entity.Name + " / " + Candidate.TypeId));
                        }
                    }
                }
            }
            return Options;
        }
        var TargetAssetType = ValueType.GetGenericArguments()[0];
        foreach (var Asset in _assets?.Assets ?? Array.Empty<AssetDescriptor>())
        {
            if (Asset.Exists && EditorAssetReferenceTypes.Matches(Asset.Type, TargetAssetType))
            {
                Options.Add((Asset.Id, Asset.Name));
            }
        }
        return Options;
    }

    internal string BuildCollectionGuardPrefix(
        ComponentRecord Component,
        string Path,
        JsonNode? Value,
        string ActionGuardPrefix)
    {
        return ActionGuardPrefix +
            "editor.component-collection-value:" + Component.ComponentId + ":" +
            Uri.EscapeDataString(Path + "|" + CollectionEditing.Fingerprint(Value)) + ":";
    }

    internal string BuildCollectionActionPrefix(
        ComponentRecord Component,
        string Path,
        JsonNode? Value,
        Type ElementType,
        string ActionGuardPrefix)
    {
        var Guard = BuildCollectionGuardPrefix(Component, Path, Value, ActionGuardPrefix);
        return Guard + "editor.component-list:" + Component.ComponentId + ":" + Uri.EscapeDataString(
            Path + "|" + DefaultElement(ElementType) + "|" + CollectionEditing.Fingerprint(Value)) + ":";
    }

    internal string BuildNullObjectCreateAction(
        ComponentRecord Component,
        string Path,
        Type ValueType,
        string ActionGuardPrefix)
    {
        var Initial = Components!.Data(ValueType).Defaults(Components);
        return ActionGuardPrefix + "editor.component-field:" + Component.ComponentId + ":" +
            Uri.EscapeDataString(ComponentRevision + "|json|" + Path + "|null") + ":" + Initial.ToJsonString();
    }

    internal int CountComponentCustomizations(
        WorldEntity Entity,
        ComponentRecord Component,
        ComponentDescriptor Descriptor)
    {
        if (!PropertyInspector.HasCustomizations)
        {
            return 0;
        }
        var Source = PrepareComponentPropertySource(Component, Descriptor);
        return PropertyInspector.CountMatchingExtensions(Source, Component.TypeId);
    }

    internal static string FormatInspectorFieldText(JsonNode? Value, Type ValueType)
    {
        return InspectorFieldText(Value, ValueType);
    }

    internal static string FormatInspectorComponentTitle(string Name)
    {
        return InspectorComponentTitle(Name);
    }

    internal static string ResolveComponentIconName(string TypeId)
    {
        return TypeId switch
        {
            "engine.transform" => "move",
            "engine.mesh-renderer" => "mesh",
            "engine.camera" => "camera",
            "engine.light" => "light",
            "engine.audio-source" => "audio",
            "engine.audio-listener" => "audio",
            _ => "data",
        };
    }

    public void RegisterComponentModule(Assembly assembly, string moduleId, string generationId)
    {
        if (Components is null)
        {
            throw new InvalidOperationException("World is not loaded");
        }

        Components.RegisterAssembly(assembly, moduleId, generationId);
        foreach (var Type in assembly.GetTypes().Where(Type =>
                     !Type.IsAbstract && typeof(DataAsset).IsAssignableFrom(Type)))
        {
            DataAssetTypes.Register(Type);
        }
    }
    public void CompleteComponentRegistration()
    {
        if (Components is not null) Components.AssetExists = (id, type) => _assets?.Find(id) is { Exists: true } asset &&
            EditorAssetReferenceTypes.Matches(asset.Type, type);
        Components?.ValidateRegistrations();
        _world?.Data.Validate(Components!);
        RefreshComponentInspector(force: true);
    }
    private void BeginComponentPlay()
    {
        ActivateMainWorld();
        if (_world is null) return;
        _pressedKeys.Clear();
        _viewportKeyFocus = false;
        _gizmoDragging = false;
        _orbiting = false;
        _panning = false;
        _rightPointerPending = false;
        _rightPointerDragging = false;
        _playAuthoringWorld = _world;
        _playSelection = SelectedEntityId;
        AudioRuntimeService.BindAssets(_assets);
        AudioRuntimeService.SetPaused(false);
        var PieSaveGame = new SaveGameService(new MemorySaveGameStorage());
        Instance = new SharpEngine.Subsystems.RuntimeInstance(_assets, SubsystemLifetime, _inputRuntime, "main", AudioRuntimeService, PieSaveGame);
        Instance.OnClearRuntimeUi = _uiRuntime.ClearScreen;
        Instance.WorldLoaded += HandlePieWorldLoaded;
        try
        {
            _runtimeWorld = Instance.CreateWorld(_world.Data, _world.Registry);
        }
        catch
        {
            Instance.WorldLoaded -= HandlePieWorldLoaded;
            Instance.OnClearRuntimeUi = null;
            Instance.Dispose();
            Instance = null;
            throw;
        }
        _world = new WorldDocument(_runtimeWorld.Frame, _world.Registry, "runtime:" + _world.SourcePath);
        _inspectorEditing = false;
        PrePlayUiStack = _uiRuntime.CaptureStackSnapshot();
        var ViewportW = _lastViewport.Width > 1.0f ? _lastViewport.Width : 1280.0f;
        var ViewportH = _lastViewport.Height > 1.0f ? _lastViewport.Height : 720.0f;
        PieUiScreenHost.EnterPlay(_assets, ViewportW, ViewportH);
        MarkExtensionUiDirty();
        RefreshExtensionUi();
        RefreshLists();
        RefreshComponentInspector(force: true);
    }
    private void EndComponentPlay()
    {
        ReleasePlayInputCapture();
        PieUiScreenHost.ExitPlay();
        if (PrePlayUiStack is not null)
        {
            _uiRuntime.RestoreStackSnapshot(PrePlayUiStack);
            PrePlayUiStack = null;
        }
        MarkExtensionUiDirty();
        RefreshExtensionUi();
        if (Instance is not null)
        {
            Instance.WorldLoaded -= HandlePieWorldLoaded;
            Instance.OnClearRuntimeUi = null;
        }
        _runtimeWorld?.Dispose();
        _runtimeWorld = null;
        Instance?.Dispose();
        Instance = null;
        AudioRuntimeService.StopAll();
        AudioRuntimeService.SetPaused(false);
        AudioRuntimeService.ClearNativeBuffer();
        if (_playAuthoringWorld is not null)
        {
            _world = _playAuthoringWorld;
        }
        _playAuthoringWorld = null;
        var restore = SelectedEntityId is { } selected && _world?.Entities.Any(e => e.Id == selected) == true ? selected :
            _playSelection is { } previous && _world?.Entities.Any(e => e.Id == previous) == true ? previous : null;
        _selection = restore is null ? EditorSelection.Scene : new(EditorSelectionKind.Entity, restore);
        _inspectorEditing = false;
        _componentMarkup = "";
        RefreshWorldTitle();
        RefreshLists();
        RefreshInspector();
        RefreshComponentInspector(force: true);
    }
    private void HandlePieWorldLoaded(WorldTransitionEvent Event)
    {
        if (Instance is null)
        {
            return;
        }
        var NextRuntimeWorld = Instance.ActiveWorld;
        if (NextRuntimeWorld is null)
        {
            return;
        }
        _runtimeWorld = NextRuntimeWorld;
        var SourceLabel = string.IsNullOrWhiteSpace(Event.SourcePath) ? "<runtime>" : Event.SourcePath;
        _world = new WorldDocument(NextRuntimeWorld.Frame, NextRuntimeWorld.Registry, "runtime:" + SourceLabel);
        var CurrentSelection = SelectedEntityId;
        if (CurrentSelection is not null && _world.Entities.All(Entity => Entity.Id != CurrentSelection))
        {
            _selection = EditorSelection.Scene;
        }
        _inspectorEditing = false;
        _componentMarkup = string.Empty;
        RefreshWorldTitle();
        RefreshLists();
        RefreshInspector();
        RefreshComponentInspector(force: true);
    }
    private void UpdateComponentRuntime(float DeltaSeconds)
    {
        if (_runtimeWorld is null || _world is null || Instance is null)
        {
            return;
        }
        var PreviousIds = string.Join('|', _world.Entities.Select(Entity => Entity.Id));
        try
        {
            Instance.Tick(DeltaSeconds);
        }
        catch (InvalidDataException Error)
        {
            if (Instance.LastTransitionStatus == WorldTransitionStatus.Rejected)
            {
                SetStatus(Error.Message);
            }
            else
            {
                throw;
            }
        }
        if (_runtimeWorld is not null && _world is not null)
        {
            _world.ApplyRuntimeFrame(_runtimeWorld.Frame);
            if (PreviousIds != string.Join('|', _world.Entities.Select(Entity => Entity.Id)))
            {
                RefreshHierarchy();
            }
        }
    }
    private void CommitCameraNavigation(WorldEntity camera, WorldVector3 position, WorldVector3 rotation)
    {
        if (_runtimeWorld is { } runtime)
        {
            var transform = camera.Components.Single(c => c.TypeId == "engine.transform");
            _ = runtime.Patch(transform.ComponentId, new() { ["Position"] = new JsonArray(position.X, position.Y, position.Z),
                ["Rotation"] = new JsonArray(rotation.X, rotation.Y, rotation.Z) }, runtime.Revision).Value;
            _world!.ApplyRuntimeFrame(runtime.Frame);
        }
        else if (_authoring is not null)
        {
            var result = _authoring.SetTransform(new(camera.Id, new(position, rotation, camera.Scale),
                _authoring.DocumentRevision, _cameraTransactionGroup));
            if (!result.Success) SetStatus(result.Message);
        }
        RefreshWorldTitle(); RefreshInspector();
    }
    public string DescribeComponentsJson() => new JsonObject
    {
        ["schemaVersion"] = 1, ["context"] = _runtimeWorld is null ? "authoring" : "runtime", ["revision"] = ComponentRevision,
        ["types"] = new JsonArray((Components?.Types ?? []).OrderBy(t => t.TypeId, StringComparer.Ordinal).Select(t => (JsonNode)new JsonObject
        { ["typeId"] = t.TypeId, ["schemaVersion"] = t.SchemaVersion, ["name"] = t.DisplayName, ["moduleId"] = t.ModuleId,
            ["moduleGenerationId"] = t.GenerationId, ["menuPath"] = t.MenuPath, ["single"] = t.Single,
            ["schema"] = t.Schema(Components!), ["defaults"] = t.CreateDefaultState(Components!) }).ToArray()),
        ["document"] = _world?.Data.ToJson(),
        ["diagnostics"] = JsonSerializer.SerializeToNode(_runtimeWorld?.Diagnostics ?? []),
        ["navigation"] = _runtimeWorld?.Navigation.ToJson(),
        ["physics"] = _runtimeWorld?.Physics.ToJson(),
        ["particles"] = _runtimeWorld?.Particles.ToJson(),
        ["animation"] = _runtimeWorld is null ? null : new SharpEngine.Animation.AnimationSnapshot(_runtimeWorld.Frame).ToJson(),
        ["subsystems"] = DescribeSubsystems(),
    }.ToJsonString();

    /// <summary>Shared UI/MCP authoring and runtime mutation surface.</summary>
    public JsonObject EditComponent(JsonObject request)
    {
        var before = ComponentRevision;
        try
        {
            if (_world is null || _authoring is null) throw new InvalidOperationException("World is unavailable");
            var context = request["context"]!.GetValue<string>();
            if (context != (_runtimeWorld is null ? "authoring" : "runtime")) throw new InvalidOperationException("CONTEXT_MISMATCH");
            if (request["expectedRevision"]!.GetValue<ulong>() != before) throw new InvalidOperationException("REVISION_CONFLICT");
            var operation = request["operation"]!.GetValue<string>();
            var entityId = request["entityId"]?.GetValue<string>() ?? SelectedEntityId ?? "";
            var componentId = request["componentId"]?.GetValue<string>() ?? "";
            var initialIds = _world.Data.Entities.Select(e => e.EntityId).Concat(_world.Data.Entities.SelectMany(e => e.Components).Select(c => c.ComponentId)).ToHashSet();
            WorldEditResult? result = null;
            if (_runtimeWorld is { } runtime)
            {
                switch (operation)
                {
                    case "add": _ = runtime.AddComponent(entityId, request["typeId"]!.GetValue<string>(), request["state"] as JsonObject).Value; break;
                    case "remove": _ = runtime.RemoveComponent(entityId, componentId).Value; break;
                    case "patch": _ = runtime.Patch(componentId, request["state"]!.AsObject(), before).Value; break;
                    case "reset": _ = runtime.Reset(componentId, before).Value; break;
                    case "enabled": runtime.FindComponent(componentId)!.Enabled = request["value"]!.GetValue<bool>(); break;
                    case "active": runtime.FindEntity(entityId)!.ActiveSelf = request["value"]!.GetValue<bool>(); break;
                    case "create-entity": _ = runtime.CreateEntity(request["name"]?.GetValue<string>() ?? "Entity", request["parentId"]?.GetValue<string>()).Value; break;
                    case "destroy-entity": _ = runtime.DestroyEntity(entityId).Value; break;
                    default: throw new InvalidOperationException("Unsupported Runtime operation");
                }
                _world.ApplyRuntimeFrame(runtime.Frame);
            }
            else result = _authoring.Edit("component." + operation, before, data =>
            {
                var entity = data.Entities.FirstOrDefault(e => e.EntityId == entityId);
                var component = entity?.Components.FirstOrDefault(c => c.ComponentId == componentId);
                switch (operation)
                {
                    case "add": data.AddComponent(Components!, entityId, request["typeId"]!.GetValue<string>(), request["state"] as JsonObject); break;
                    case "remove": data.RemoveComponent(Components!, entityId, componentId); break;
                    case "patch":
                        if (component is null || Components!.Find(component.TypeId) is null) throw new InvalidOperationException("Unknown component");
                        foreach (var (field, value) in request["state"]!.AsObject()) component.State[field] = value?.DeepClone();
                        break;
                    case "reset": component!.State = Components!.Find(component.TypeId)!.CreateDefaultState(Components); break;
                    case "enabled": component!.Enabled = request["value"]!.GetValue<bool>(); break;
                    case "active": entity!.ActiveSelf = request["value"]!.GetValue<bool>(); break;
                    case "create-entity": data.CreateEntity(Components!, request["name"]?.GetValue<string>() ?? "Entity", request["parentId"]?.GetValue<string>()); break;
                    case "duplicate-entity":
                        if (entity is null) throw new InvalidOperationException("Entity not found");
                        DuplicateEntitySubtree(data, Components!, entityId);
                        break;
                    case "destroy-entity": data.DestroyEntity(Components!, entityId); break;
                    case "reorder":
                        var target = request["index"]!.GetValue<int>();
                        if (target < 0 || target >= entity!.Components.Count) throw new InvalidOperationException("Invalid component index");
                        entity.Components.Remove(component!); entity.Components.Insert(target, component!); break;
                    default: throw new InvalidOperationException("Unknown component operation");
                }
            }, [entityId], request["transactionGroupId"]?.GetValue<string>());
            if (result is { Success: false }) throw new InvalidOperationException(result.Message);
            var finalIds = _world.Data.Entities.Select(e => e.EntityId).Concat(_world.Data.Entities.SelectMany(e => e.Components).Select(c => c.ComponentId)).ToHashSet();
            if (operation == "create-entity") _selection = new(EditorSelectionKind.Entity, _world.Entities.Last().Id);
            if (operation == "duplicate-entity")
            {
                var CreatedEntityId = _world.Data.Entities
                    .Select(Entity => Entity.EntityId)
                    .FirstOrDefault(Id => !initialIds.Contains(Id));
                if (!string.IsNullOrEmpty(CreatedEntityId))
                {
                    _selection = new(EditorSelectionKind.Entity, CreatedEntityId);
                }
            }
            if (SelectedEntityId is { } selection && _world.Entities.All(e => e.Id != selection)) _selection = EditorSelection.Scene;
            _inspectorEditing = _inspectorGesture is not null || ValueEditing || ValuePointerCommit;
            _inspectorGestureRevision = ComponentRevision;
            _lastInspectorError = string.Empty;
            _uiText["componentError"] = string.Empty;
            _nativeApi.SetUiText("componentError", string.Empty);
            RefreshHierarchy(); RefreshWorldTitle();
            if (!_inspectorEditing) { RefreshInspector(); RefreshComponentInspector(force: true); }
            RefreshPrefabEditor();
            return new() { ["success"] = true, ["context"] = context, ["beforeRevision"] = before, ["afterRevision"] = ComponentRevision,
                ["transactionId"] = result?.Transaction?.TransactionId.ToString(), ["dirty"] = _runtimeWorld is null && IsDirty,
                ["createdIds"] = new JsonArray(finalIds.Except(initialIds).Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
                ["deletedIds"] = new JsonArray(initialIds.Except(finalIds).Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()) };
        }
        catch (Exception error)
        {
            SetInspectorError(error.Message);
            return new() { ["success"] = false, ["beforeRevision"] = before, ["afterRevision"] = ComponentRevision,
                ["diagnostics"] = new JsonArray(new JsonObject { ["code"] = error is ComponentValidationException validation ? validation.Code : "COMPONENT_EDIT_REJECTED",
                    ["severity"] = "error", ["message"] = error.Message, ["fieldPath"] = error is ComponentValidationException field ? field.FieldPath : "",
                    ["revision"] = ComponentRevision, ["retryable"] = error.Message.Contains("REVISION_CONFLICT") }) };
        }
    }
    private static void DuplicateEntitySubtree(SceneData Data, ComponentRegistry Registry, string RootEntityId)
    {
        var SourceSubtree = Data.Subtree(RootEntityId).ToArray();
        var IdMap = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var Index = 0; Index < SourceSubtree.Length; Index++)
        {
            var SourceEntity = SourceSubtree[Index];
            IdMap[SourceEntity.EntityId] = Guid.NewGuid().ToString("N");
            for (var CompIndex = 0; CompIndex < SourceEntity.Components.Count; CompIndex++)
            {
                IdMap[SourceEntity.Components[CompIndex].ComponentId] = Guid.NewGuid().ToString("N");
            }
        }

        var Clones = new List<EntityRecord>(SourceSubtree.Length);
        for (var Index = 0; Index < SourceSubtree.Length; Index++)
        {
            var SourceEntity = SourceSubtree[Index];
            var Clone = SourceEntity.Clone();
            Clone.EntityId = IdMap[SourceEntity.EntityId];
            if (Index == 0)
            {
                Clone.Name = SourceEntity.Name + " (Copy)";
            }
            else if (SourceEntity.ParentId is not null && IdMap.TryGetValue(SourceEntity.ParentId, out var MappedParent))
            {
                Clone.ParentId = MappedParent;
            }
            for (var CompIndex = 0; CompIndex < Clone.Components.Count; CompIndex++)
            {
                var CloneComponent = Clone.Components[CompIndex];
                CloneComponent.ComponentId = IdMap[CloneComponent.ComponentId];
                var Descriptor = Registry.Find(CloneComponent.TypeId);
                if (Descriptor is not null)
                {
                    for (var FieldIndex = 0; FieldIndex < Descriptor.Fields.Count; FieldIndex++)
                    {
                        var Field = Descriptor.Fields[FieldIndex];
                        CloneComponent.State[Field.Name] = ComponentValue.Remap(
                            CloneComponent.State[Field.Name],
                            Field.ValueType,
                            Registry,
                            Id => IdMap.TryGetValue(Id, out var Mapped) ? Mapped : Id);
                    }
                }
            }
            Clones.Add(Clone);
        }

        Data.Entities.AddRange(Clones);
    }

    internal bool DuplicateSelectedEntity()
    {
        if (PlayState != EditorPlayState.Stopped || _world is null || _authoring is null || SelectedEntityId is null)
        {
            return false;
        }
        var Request = ComponentRequest("duplicate-entity");
        Request["entityId"] = SelectedEntityId;
        var Result = EditComponent(Request);
        var Succeeded = Result["success"]?.GetValue<bool>() == true;
        if (Succeeded)
        {
            MarkExtensionUiDirty();
            SetStatus($"Duplicated entity · {SelectedEntityId}");
        }
        return Succeeded;
    }

    private JsonObject ComponentRequest(string operation)
    {
        var result = new JsonObject { ["operation"] = operation, ["context"] = _runtimeWorld is null ? "authoring" : "runtime",
            ["expectedRevision"] = ComponentRevision, ["entityId"] = SelectedEntityId };
        if (operation == "create-entity" && _activePrefabPath is not null)
            result["parentId"] = SelectedEntityId ?? _world!.Data.Entities.Single(e => e.ParentId is null).EntityId;
        return result;
    }
    private bool HandleComponentAction(string action)
    {
        if (!action.StartsWith("editor.component-", StringComparison.Ordinal)) return false;
        var parts = action["editor.component-".Length..].Split(':', 4);
        try
        {
            switch (parts[0])
            {
                case "gesture": _inspectorGesture = Guid.NewGuid().ToString("N"); _inspectorGestureRevision = ComponentRevision; _inspectorEditing = true; return true;
                case "gesture-end": _inspectorGesture = null; _inspectorEditing = false; RefreshComponentInspector(force: true); return true;
                case "fold":
                    if (!_collapsedFields.Add(parts[1])) _collapsedFields.Remove(parts[1]);
                    PropertyInspector.InvalidateAll();
                    RefreshComponentInspector(force: true); return true;
                case "drop":
                {
                    var request = ComponentRequest("reorder"); request["componentId"] = parts[1];
                    request["index"] = SelectedEntity!.Record.Components.FindIndex(c => c.ComponentId == parts[2]);
                    _ = EditComponent(request); return true;
                }
                case "focus": _inspectorEditing = true; return true;
                case "blur": _inspectorEditing = false; RefreshComponentInspector(); return true;
                case "cancel": _inspectorEditing = false; RefreshComponentInspector(force: true); return true;
                case "menu": _addComponentOpen = !_addComponentOpen; RefreshComponentInspector(force: true); return true;
                case "search": _componentSearch = string.Join(':', parts.Skip(1)); RefreshAddComponentMenu(); return true;
                case "collapse": if (!_collapsedComponents.Add(parts[1])) _collapsedComponents.Remove(parts[1]); RefreshComponentInspector(force: true); return true;
                case "field":
                {
                    // componentId, encoded path, value; revision captured when the field was rendered.
                    var payload = Uri.UnescapeDataString(parts[2]).Split('|', 4);
                    var owner = _world!.Data.Entities.Single(e => e.Components.Any(c => c.ComponentId == parts[1]));
                    var component = owner.Components.Single(c => c.ComponentId == parts[1]);
                    var segments = payload[2].Split('/');
                    var state = (JsonObject)component.State.DeepClone();
                    JsonNode cursor = state;
                    for (int i = 0; i < segments.Length - 1; i++) cursor = cursor is JsonArray array ? array[int.Parse(segments[i])]! : cursor[segments[i]]!;
                    var text = parts.Length > 3 ? parts[3] : "";
                    JsonNode? value = payload[1] switch
                    { "string" => JsonValue.Create(text), "reference" => text.Length == 0 ? null : JsonValue.Create(text), "enum" => JsonValue.Create(text), _ => JsonNode.Parse(text) };
                    if (cursor is JsonArray vector) vector[int.Parse(segments[^1])] = value; else cursor[segments[^1]] = value;
                    var request = ComponentRequest("patch"); request["componentId"] = parts[1]; request["state"] = state;
                    request["entityId"] = owner.EntityId;
                    request["expectedRevision"] = ulong.Parse(payload[0], CultureInfo.InvariantCulture);
                    if (_inspectorGesture is not null)
                    {
                        request["expectedRevision"] = _runtimeWorld is null ? _inspectorGestureRevision : ComponentRevision;
                        request["transactionGroupId"] = _inspectorGesture;
                    }
                    else if (payload.Length == 4)
                    {
                        // A sibling input may still display the previous revision while its draft retains focus.
                        // Rebase only when this exact field still equals the value captured by its control.
                        JsonNode? current = component.State;
                        foreach (var segment in segments) current = current is JsonArray currentArray ? currentArray[int.Parse(segment)] : current?[segment];
                        if (!JsonNode.DeepEquals(current, JsonNode.Parse(payload[3]))) throw new InvalidOperationException("REVISION_CONFLICT: this field changed while editing");
                        request["expectedRevision"] = ComponentRevision;
                    }
                    _inspectorEditing = _inspectorGesture is not null || ValueEditing || ValuePointerCommit;
                    if (EditComponent(request)["success"]?.GetValue<bool>() != true) _inspectorEditing = true;
                    return true;
                }
                case "list":
                {
                    var Detail = Uri.UnescapeDataString(parts[2]).Split('|', 3);
                    var Owner = _world!.Data.Entities.Single(Entity => Entity.Components.Any(Component => Component.ComponentId == parts[1]));
                    var Component = Owner.Components.Single(Component => Component.ComponentId == parts[1]);
                    var State = (JsonObject)Component.State.DeepClone();
                    var Path = Detail[0].Split('/');
                    JsonNode Cursor = State;
                    foreach (var Segment in Path.SkipLast(1))
                    {
                        Cursor = Cursor is JsonArray Parent ? Parent[int.Parse(Segment, CultureInfo.InvariantCulture)]! : Cursor[Segment]!;
                    }
                    var Current = Cursor is JsonArray ParentArray ? ParentArray[int.Parse(Path[^1], CultureInfo.InvariantCulture)] : Cursor[Path[^1]];
                    if (Detail.Length != 3 || CollectionEditing.Fingerprint(Current) != Detail[2])
                    {
                        throw new InvalidOperationException("REVISION_CONFLICT: collection changed while editing");
                    }
                    var List = CollectionEditing.Apply(Current, parts[3], () => JsonNode.Parse(Detail[1]));
                    if (Current is null)
                    {
                        var TargetArray = Cursor as JsonArray;
                        if (TargetArray is not null)
                        {
                            TargetArray[int.Parse(Path[^1], CultureInfo.InvariantCulture)] = List;
                        }
                        else
                        {
                            Cursor[Path[^1]] = List;
                        }
                    }
                    var Request = ComponentRequest("patch");
                    Request["componentId"] = parts[1];
                    Request["entityId"] = Owner.EntityId;
                    Request["state"] = State;
                    _ = EditComponent(Request);
                    return true;
                }
                case "collection-value":
                {
                    var Guard = Uri.UnescapeDataString(parts[2]).Split('|', 2);
                    if (CollectionEditing.Fingerprint(ComponentCollectionValue(parts[1], Guard[0])) != Guard[1])
                    {
                        throw new InvalidOperationException("REVISION_CONFLICT: collection changed while editing");
                    }
                    return HandleComponentAction(parts[3]);
                }
            }
            if (TryHandleInspectorExtensionAction(action))
            {
                return true;
            }
            var command = ComponentRequest(parts[0]);
            if (parts[0] == "add") command["typeId"] = Uri.UnescapeDataString(parts[1]);
            else if (parts.Length > 1) command["componentId"] = parts[1];
            if (parts[0] is "enabled" or "active") command["value"] = parts[^1] == "true";
            if (parts[0] == "reorder") command["index"] = int.Parse(parts[2], CultureInfo.InvariantCulture);
            _ = EditComponent(command); return true;
        }
        catch (Exception error)
        {
            _inspectorEditing = true;
            SetInspectorError(error.Message);
            return true;
        }
    }
    private void RefreshComponentInspector(bool force = false)
    {
        if (_inspectorEditing && !force)
        {
            return;
        }
        _inspectorRefreshVersion++;
        BuiltInRetainedTools.SyncInspectorIfVisible();

        var HasCustomizations = PropertyInspector.HasCustomizations;
        if (!HasCustomizations && !_hadInspectorCustomizations)
        {
            return;
        }
        _hadInspectorCustomizations = HasCustomizations;
        var Entity = SelectedEntity;
        var Markup = new StringBuilder();
        if (Entity is not null && Components is not null)
        {
            foreach (var Component in Entity.Components)
            {
                var Type = Components.Find(Component.TypeId);
                if (Type is null)
                {
                    continue;
                }
                if (Component.TypeId != "engine.transform")
                {
                    var Source = PrepareComponentPropertySource(Component, Type);
                    Markup.Append(PropertyInspector.RenderProperties(Source));
                }
                var ExtensionMarkup = PropertyInspector.BuildComponentExtensionsMarkup(
                    CreateComponentInspectorContext(Entity, Component));
                if (ExtensionMarkup.Length > 0)
                {
                    Markup.Append(ExtensionMarkup);
                }
            }
        }
        var Html = Markup.ToString();
        if (force || Html != _componentMarkup)
        {
            _nativeApi.SetUiMarkup("componentInspector", Html);
            _componentMarkup = Html;
        }
    }
    private static string InspectorComponentTitle(string Name)
    {
        var Title = Name.EndsWith("Component", StringComparison.Ordinal) && Name.Length > 9 ? Name[..^9] : Name;
        return System.Text.RegularExpressions.Regex.Replace(Title, "(?<=[a-z0-9])(?=[A-Z])", " ");
    }
    private void RefreshAddComponentMenu()
    {
        _inspectorRefreshVersion++;
        BuiltInRetainedTools.SyncInspectorIfVisible();
    }
    private void AppendComponentField(
        StringBuilder Markup,
        ComponentRecord Component,
        ComponentField Field,
        string Path,
        JsonNode? Value,
        Type ValueType)
    {
        AppendComponentFieldGuarded(Markup, Component, Field, Path, Value, ValueType, string.Empty);
    }

    private void AppendComponentFieldGuarded(
        StringBuilder Markup,
        ComponentRecord Component,
        ComponentField Field,
        string Path,
        JsonNode? Value,
        Type ValueType,
        string ActionGuardPrefix)
    {
        var Name = Path.Contains('/') ? Path.Split('/').Last() : Field.DisplayName ?? Field.Name;
        var Schema = ComponentValue.Schema(ValueType, Components!);
        var IsVector = Schema["x-sharpengine-control"] is not null;
        var FoldId = Component.ComponentId + "-" + Uri.EscapeDataString(Path);
        if (Value is null && !ValueType.IsValueType && ValueType != typeof(string) && !ComponentValue.IsReference(ValueType) &&
            !ValueType.IsArray && !(ValueType.IsGenericType && ValueType.GetGenericTypeDefinition() == typeof(List<>)))
        {
            var Initial = Components!.Data(ValueType).Defaults(Components);
            var Action = ActionGuardPrefix + "editor.component-field:" + Component.ComponentId + ":" + Uri.EscapeDataString(ComponentRevision + "|json|" + Path + "|null") + ":" + Initial.ToJsonString();
            Markup.Append(SharpEngine.UI.UiValueEditors.Field(Name + " (null)",
                "<button data-action=\"" + Escape(Action) + "\">Create</button>"));
            return;
        }
        var Nested = Value as JsonObject;
        if (Nested is not null)
        {
            var Expanded = !_collapsedFields.Contains(FoldId);
            var Members = new StringBuilder();
            if (Expanded)
            {
                foreach (var Child in Components!.Data(ValueType).Fields.Where(CandidateField => !CandidateField.Hidden))
                {
                    AppendComponentFieldGuarded(Members, Component, Child, Path + "/" + Child.Name, Nested[Child.Name], Child.ValueType, ActionGuardPrefix);
                }
            }
            Markup.Append(SharpEngine.UI.UiStructEditor.Render("component-struct-" + FoldId,
                Name, Members.ToString(), "editor.component-fold:" + FoldId, Expanded));
            return;
        }
        if (Value is JsonArray || Value is null && (ValueType.IsArray || ValueType.IsGenericType && ValueType.GetGenericTypeDefinition() == typeof(List<>)))
        {
            if (!IsVector)
            {
                var CollectionType = CollectionEditing.ElementType(ValueType) ??
                    throw new InvalidOperationException("Unsupported collection type");
                AppendComponentCollection(Markup, Component, Field, Path, Value, CollectionType, Name, ActionGuardPrefix);
                return;
            }
            var Values = Value as JsonArray ?? new JsonArray();
            Markup.Append("<div class=\"component-nested\">");
            if (IsVector)
            {
                var Inputs = Enumerable.Range(0, Values.Count).Select(Index => ComponentInput(Component, Path + "/" + Index,
                    Values[Index], typeof(float), ActionGuardPrefix)).ToArray();
                var PickerAction = ActionGuardPrefix + "editor.component-field:" + Component.ComponentId + ":" + Uri.EscapeDataString(
                    ComponentRevision + "|json|" + Path + "|" + Value!.ToJsonString()) + ":";
                Markup.Append(ValueType == typeof(Color)
                    ? SharpEngine.UI.UiValueEditors.Color(Name, Inputs, PickerAction,
                        "color-picker-" + Component.ComponentId + "-" + Uri.EscapeDataString(Path))
                    : SharpEngine.UI.UiValueEditors.Vector(Name, Inputs, "XYZW"));
            }

            if (ValueType == typeof(Color))
            {
                Markup.Append("<div class=\"component-palette\">");
                foreach (var ColorValue in new[]
                {
                    new Color(1,1,1), new Color(0,0,0), new Color(1,0,0), new Color(0,1,0),
                    new Color(0,0,1), new Color(1,1,0), new Color(0,1,1), new Color(1,0,1),
                })
                {
                    var ColorJson = ComponentValue.Encode(ColorValue, typeof(Color), Components!)!.ToJsonString();
                    var ColorAction = ActionGuardPrefix + "editor.component-field:" + Component.ComponentId + ":" + Uri.EscapeDataString(ComponentRevision + "|json|" + Path + "|" + Value!.ToJsonString()) + ":" + ColorJson;
                    Markup.Append("<button title=\"Choose color\" style=\"background-color:rgb(").Append((int)(ColorValue.R*255)).Append(',').Append((int)(ColorValue.G*255)).Append(',').Append((int)(ColorValue.B*255)).Append(");\" data-action=\"").Append(Escape(ColorAction)).Append("\"> </button>");
                }
                Markup.Append("</div>");
            }
            Markup.Append("</div>");
            return;
        }
        var IsReference = Schema["x-sharpengine-reference"] is not null;
        var Kind = IsReference ? "reference" : ValueType.IsEnum ? "enum" : ValueType == typeof(string) ? "string" : "json";
        var ActionPrefix = ActionGuardPrefix + "editor.component-field:" + Component.ComponentId + ":" + Uri.EscapeDataString(ComponentRevision + "|" + Kind + "|" + Path + "|" + (Value?.ToJsonString() ?? "null")) + ":";
        var ControlId = "component-field-" + Component.ComponentId + "-" + Uri.EscapeDataString(Path);
        if (ValueType.IsEnum || IsReference)
        {
            var Options = new List<(string Id, string Label)>();
            if (ValueType.IsEnum)
            {
                Options.AddRange(Enum.GetNames(ValueType).Select(Name => (Name, Name)));
            }
            else
            {
                Options.Add((string.Empty, "None"));
                if (ValueType == typeof(SharpEntity))
                {
                    Options.AddRange(_world!.Entities.Select(Entity => (Entity.Id, Entity.Name)));
                }
                else if (typeof(SharpComponent).IsAssignableFrom(ValueType))
                {
                    Options.AddRange(_world!.Data.Entities.SelectMany(Entity => Entity.Components.Where(Candidate =>
                    {
                        var Descriptor = Components!.Find(Candidate.TypeId);
                        return Descriptor is not null && ValueType.IsAssignableFrom(Descriptor.RuntimeType);
                    }).Select(Candidate => (Candidate.ComponentId, Entity.Name + " / " + Candidate.TypeId))));
                }
                else
                {
                    Options.AddRange((_assets?.Assets ?? []).Where(Asset => Asset.Exists && EditorAssetReferenceTypes.Matches(
                        Asset.Type, ValueType.GetGenericArguments()[0])).Select(Asset => (Asset.Id, Asset.Name)));
                }
            }
            Markup.Append(IsReference
                ? SharpEngine.UI.UiValueEditors.Reference(Name, ControlId,
                    Value?.GetValue<string>() ?? string.Empty, Options, ActionPrefix)
                : SharpEngine.UI.UiValueEditors.Choice(Name, ControlId,
                    Value?.GetValue<string>() ?? string.Empty, Options, ActionPrefix));
        }
        else if (ValueType == typeof(bool))
        {
            var Checked = Value?.GetValue<bool>() == true;
            Markup.Append(SharpEngine.UI.UiValueEditors.Boolean(Name, ControlId, Checked, ActionPrefix + (!Checked ? "true" : "false")));
        }
        else
        {
            var Input = ComponentInput(Component, Path, Value, ValueType, ActionGuardPrefix);
            if (Field.Minimum is not null && Field.Maximum is not null)
            {
                var RangeInput = new SharpEngine.UI.UiValueInput(ControlId,
                    InspectorFieldText(Value, ValueType), ActionPrefix,
                    Kind: ValueType == typeof(float) || ValueType == typeof(double) ? "number" : "integer");
                Markup.Append(SharpEngine.UI.UiValueEditors.Range(Name, RangeInput,
                    Field.Minimum.Value, Field.Maximum.Value,
                    ValueType == typeof(float) || ValueType == typeof(double) ? 0.01 : 1, Field.Tooltip));
            }
            else
            {
                Markup.Append(ValueType == typeof(string) && Field.Lines > 0 ?
                    SharpEngine.UI.UiValueEditors.Multiline(Name, Input, Field.Lines, Field.Tooltip) :
                    SharpEngine.UI.UiValueEditors.Text(Name, Input, Field.Tooltip));
            }
        }
    }

    private SharpEngine.UI.UiValueInput ComponentInput(ComponentRecord Component, string Path, JsonNode? Value, Type Type, string ActionGuardPrefix = "")
    {
        var Kind = Type == typeof(string) ? "string" : "json";
        var Prefix = ActionGuardPrefix + "editor.component-field:" + Component.ComponentId + ":" + Uri.EscapeDataString(ComponentRevision + "|" + Kind + "|" + Path + "|" + (Value?.ToJsonString() ?? "null")) + ":";
        return new SharpEngine.UI.UiValueInput("component-field-" + Component.ComponentId + "-" + Uri.EscapeDataString(Path),
            InspectorFieldText(Value, Type), Prefix, Kind: Type == typeof(string) ? "text" : "number");
    }

    private sealed class ComponentPropertyTreeSource : IPropertyTreeDataSource
    {
        private readonly EditorRuntime Runtime;
        private ComponentRecord? CurrentComponent;
        private ComponentDescriptor? CurrentType;
        private string CachedSourceId = string.Empty;

        public ComponentPropertyTreeSource(EditorRuntime Runtime)
        {
            this.Runtime = Runtime;
        }

        public void Bind(ComponentRecord Component, ComponentDescriptor Descriptor)
        {
            CurrentComponent = Component;
            CurrentType = Descriptor;
            CachedSourceId = "component:" + Component.ComponentId;
        }

        public string SourceId
        {
            get
            {
                return CachedSourceId;
            }
        }

        public ulong Revision
        {
            get
            {
                return Runtime.ComponentRevision;
            }
        }

        public bool IsReadOnly
        {
            get
            {
                return false;
            }
        }

        public object? SchemaStamp
        {
            get
            {
                return CurrentType;
            }
        }

        public object? AssetStamp
        {
            get
            {
                return Runtime._assets;
            }
        }

        public string ViewStamp
        {
            get
            {
                return Runtime._runtimeWorld is null ? "a" : "r";
            }
        }

        public string ContainerPrefix
        {
            get
            {
                return string.Empty;
            }
        }

        public string ContainerSuffix
        {
            get
            {
                return string.Empty;
            }
        }

        public void OnRebuildStarting()
        {
        }

        public IReadOnlyList<PropertyNodeDescriptor> GetRootProperties()
        {
            if (CurrentComponent is null || CurrentType is null || Runtime.Components is null)
            {
                return Array.Empty<PropertyNodeDescriptor>();
            }
            var Nodes = new List<PropertyNodeDescriptor>();
            for (var Index = 0; Index < CurrentType.Fields.Count; Index++)
            {
                var Field = CurrentType.Fields[Index];
                if (Field.Hidden)
                {
                    continue;
                }
                var Property = CurrentType.RuntimeType.GetProperty(Field.Name,
                    BindingFlags.Instance | BindingFlags.Public);
                var Attributes = Property is null
                    ? Array.Empty<Attribute>()
                    : Property.GetCustomAttributes(true).OfType<Attribute>().ToArray();
                var Schema = ComponentValue.Schema(Field.ValueType, Runtime.Components);
                var Kind = ClassifyComponentFieldKind(Field.ValueType, Schema);
                var ElementId = Kind == PropertyNodeKind.Collection
                    ? "component-collection-" + CurrentComponent.ComponentId + "-" + Uri.EscapeDataString(Field.Name)
                    : Kind == PropertyNodeKind.Struct
                        ? "component-struct-" + CurrentComponent.ComponentId + "-" + Uri.EscapeDataString(Field.Name)
                        : "component-field-" + CurrentComponent.ComponentId + "-" + Uri.EscapeDataString(Field.Name);
                Nodes.Add(new PropertyNodeDescriptor(
                    CachedSourceId,
                    Field.Name,
                    Field.Name,
                    Field.DisplayName ?? Field.Name,
                    Field.ValueType,
                    Kind,
                    ElementId,
                    CurrentComponent.State[Field.Name],
                    false,
                    Field.Header,
                    Field.Tooltip,
                    Field.Minimum,
                    Field.Maximum,
                    Field.Lines,
                    Attributes,
                    Field));
            }
            return Nodes;
        }

        public string RenderDefaultNode(PropertyNodeDescriptor Node)
        {
            if (CurrentComponent is null || Node.Tag is not ComponentField Field)
            {
                return string.Empty;
            }
            var Builder = new StringBuilder();
            if (Node.SectionHeader is not null)
            {
                Builder.Append("<div class=\"component-title\">")
                    .Append(Escape(Node.SectionHeader))
                    .Append("</div>");
            }
            Runtime.AppendComponentField(
                Builder,
                CurrentComponent,
                Field,
                Field.Name,
                CurrentComponent.State[Field.Name],
                Field.ValueType);
            return Builder.ToString();
        }

        public bool TryHandleDefaultAction(string Action)
        {
            return false;
        }

        private static PropertyNodeKind ClassifyComponentFieldKind(Type ValueType, JsonObject Schema)
        {
            if (ValueType == typeof(bool))
            {
                return PropertyNodeKind.Boolean;
            }
            if (ValueType.IsEnum)
            {
                return PropertyNodeKind.Enum;
            }
            if (ValueType == typeof(Color))
            {
                return PropertyNodeKind.Color;
            }
            if (Schema["x-sharpengine-control"] is not null)
            {
                return PropertyNodeKind.Vector;
            }
            var Reference = Schema["x-sharpengine-reference"];
            if (Reference is not null)
            {
                if (ValueType == typeof(SharpEntity))
                {
                    return PropertyNodeKind.EntityReference;
                }
                if (typeof(SharpComponent).IsAssignableFrom(ValueType))
                {
                    return PropertyNodeKind.ComponentReference;
                }
                return PropertyNodeKind.AssetReference;
            }
            if (ValueType == typeof(string))
            {
                return PropertyNodeKind.String;
            }
            if (ValueType == typeof(byte) || ValueType == typeof(short) || ValueType == typeof(int) ||
                ValueType == typeof(long) || ValueType == typeof(ushort) || ValueType == typeof(uint) ||
                ValueType == typeof(ulong) || ValueType == typeof(float) || ValueType == typeof(double) ||
                ValueType == typeof(decimal))
            {
                return PropertyNodeKind.Number;
            }
            if (CollectionEditing.ElementType(ValueType) is not null)
            {
                return PropertyNodeKind.Collection;
            }
            if (ValueType != typeof(string) && !ValueType.IsPrimitive)
            {
                return PropertyNodeKind.Struct;
            }
            return PropertyNodeKind.Custom;
        }
    }

    private ComponentPropertyTreeSource? ComponentTreeSource;

    private ComponentPropertyTreeSource PrepareComponentPropertySource(
        ComponentRecord Component,
        ComponentDescriptor Descriptor)
    {
        ComponentTreeSource ??= new ComponentPropertyTreeSource(this);
        ComponentTreeSource.Bind(Component, Descriptor);
        return ComponentTreeSource;
    }

    private ComponentInspectorContext CreateComponentInspectorContext(WorldEntity Entity, ComponentRecord Component)
    {
        return new ComponentInspectorContext(
            Entity.Id,
            Component.ComponentId,
            Component.TypeId,
            (JsonObject)Component.State.DeepClone(),
            false,
            ComponentRevision,
            Patch =>
            {
                var Request = ComponentRequest("patch");
                Request["entityId"] = Entity.Id;
                Request["componentId"] = Component.ComponentId;
                Request["state"] = Patch;
                _ = EditComponent(Request);
            });
    }

    private bool TryHandleInspectorExtensionAction(string Action)
    {
        if (SelectedEntity is not { } Entity || Components is null)
        {
            return false;
        }
        for (var Index = 0; Index < Entity.Components.Count; Index++)
        {
            var Component = Entity.Components[Index];
            var Descriptor = Components.Find(Component.TypeId);
            if (Descriptor is null)
            {
                continue;
            }
            if (PropertyInspector.TryHandleComponentExtensionAction(
                    CreateComponentInspectorContext(Entity, Component), Action))
            {
                return true;
            }
            var Source = PrepareComponentPropertySource(Component, Descriptor);
            if (PropertyInspector.TryHandleAction(Source, Action))
            {
                return true;
            }
        }
        return false;
    }

    private string DefaultElement(Type type) => ComponentValue.Encode(type.IsValueType ? Activator.CreateInstance(type) : type == typeof(string) ? "" : null, type, Components!)?.ToJsonString() ?? "null";
    private static string InspectorFieldText(JsonNode? Value, Type ValueType)
    {
        if (ValueType == typeof(string))
        {
            return Value?.GetValue<string>() ?? "";
        }
        var Text = Value?.ToJsonString() ?? "null";
        if (Value is not null && (ValueType == typeof(float) || ValueType == typeof(double)))
        {
            var Number = double.Parse(Text, CultureInfo.InvariantCulture);
            return Number.ToString("G6", CultureInfo.InvariantCulture);
        }
        return Text;
    }
}
