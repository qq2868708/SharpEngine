using SharpEngine.Settings;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace SharpEngine.Editor;

public sealed partial class EditorRuntime
{
    private const string EngineSettingsHostId = "settings.engine";
    private const string ProjectSettingsHostId = "settings.project";
    private DevelopmentSettingsRegistry? _developmentSettings;
    private readonly HashSet<string> _openSettingsHosts = new(StringComparer.Ordinal);
    private readonly Dictionary<SettingsScope, string> _activeSettingsPages = new();
    private long _nextSettingsDiskCheck;
    private ulong SettingsInspectorRevision = 1;
    private SettingsPropertyTreeSource? SettingsTreeSource;

    public string DescribeSettingsJson() => _developmentSettings?.Describe()
        .ToJsonString(new JsonSerializerOptions(JsonSerializerOptions.Default) { WriteIndented = true }) ??
        "{\"schemaVersion\":1,\"pages\":[]}";

    internal void RegisterProjectSettingsAssembly(Assembly assembly)
    {
        var registry = _developmentSettings ??
            throw new InvalidOperationException("Development Settings are not initialized");
        registry.RegisterAssembly(assembly, SettingsScope.Project);
        EnsureActiveSettingsPage(SettingsScope.Project);
        RefreshSettingsWindow(SettingsScope.Project);
    }

    private void InitializeDevelopmentSettings()
    {
        _developmentSettings = new DevelopmentSettingsRegistry(_projectRoot, _engineRoot);
        try
        {
            _developmentSettings.RegisterAssembly(typeof(EditorRuntime).Assembly,
                SettingsScope.Engine);
            ImportLegacyNavigationSettings();
        }
        catch
        {
            _developmentSettings.Dispose();
            _developmentSettings = null;
            throw;
        }
        EnsureActiveSettingsPage(SettingsScope.Engine);
    }

    private void PollDevelopmentSettings()
    {
        var now = Environment.TickCount64;
        if (now < _nextSettingsDiskCheck) return;
        _nextSettingsDiskCheck = now + 1000;
        if (_developmentSettings?.ReloadChangedFiles() != true) return;
        SettingsInspectorRevision++;
        RefreshSettingsUi();
    }

    private void ImportLegacyNavigationSettings()
    {
        var page = _developmentSettings!.Find(SettingsScope.Engine, "sharpengine.editor-navigation")!;
        if (page.Path is not null && File.Exists(page.Path)) return;
        var legacyPath = Path.Combine(_projectRoot ?? _engineRoot, "Saved", "Config", "EngineSettings.json");
        if (!File.Exists(legacyPath)) return;
        using var legacy = JsonDocument.Parse(File.ReadAllText(legacyPath));
        var data = legacy.RootElement;
        if (data.GetProperty("schemaVersion").GetInt32() != 1 ||
            data.EnumerateObject().Any(property => property.Name is not ("schemaVersion" or "invertYAxis")))
            throw new InvalidDataException($"Unsupported legacy settings: {legacyPath}");
        if (!_developmentSettings.TrySet(SettingsScope.Engine, page.Attribute.Id, "invertYAxis",
                data.GetProperty("invertYAxis").GetBoolean() ? "true" : "false", out var error))
            throw new InvalidDataException(error);
        // Leave the original preference file untouched. Explicit Save creates the new document.
    }

    private bool ConfirmDevelopmentSettingsClose()
    {
        foreach (var page in _developmentSettings?.Descriptors.Where(page => page.IsDirty) ?? [])
        {
            var choice = NativeEngineApi.PromptUnsavedWorld(_windowHandle,
                $"{ScopeTitle(page.Attribute.Scope)} / {page.DisplayName}");
            if (choice == UnsavedWorldChoice.Cancel) return false;
            if (choice == UnsavedWorldChoice.Save &&
                !_developmentSettings!.Save(page.Attribute.Scope, page.Attribute.Id, out var error))
            {
                OpenSettingsWindow(page.Attribute.Scope);
                _nativeApi.SetHostMarkup(ScopeHost(page.Attribute.Scope), "settings-feedback",
                    $"<span>{EscapeSettings(error)}</span>");
                SetStatus($"Settings could not be saved: {error}");
                return false;
            }
        }
        return true;
    }

    private void ShutdownDevelopmentSettings()
    {
        foreach (var hostId in _openSettingsHosts.ToArray())
            _nativeApi.DestroyDockWindow(hostId);
        _openSettingsHosts.Clear();
        _activeSettingsPages.Clear();
        SettingsValueEditing.Clear();
        SettingsValuePointerCommit.Clear();
        SettingsCollectionRefreshPending.Clear();
        SettingsMapOrders.Clear();
        SettingsMapExpanded.Clear();
        CollapsedSettingsStructures.Clear();
        _developmentSettings?.Dispose();
        _developmentSettings = null;
    }

    private bool HandleDevelopmentSettingsAction(string hostId, string action)
    {
        if (HandleSettingsStructureAction(action))
        {
            return true;
        }
        if (HandleSettingsCollectionAction(action))
        {
            return true;
        }
        if (action == "window.closed" && TryScopeFromHost(hostId, out var closedScope))
        {
            _nativeApi.DestroyDockWindow(hostId);
            _openSettingsHosts.Remove(hostId);
            SettingsValueEditing.Remove(closedScope);
            SettingsValuePointerCommit.Remove(closedScope);
            SettingsCollectionRefreshPending.Remove(closedScope);
            SetStatus($"{ScopeTitle(closedScope)} closed");
            return true;
        }
        if (action == "editor.engine-settings")
        {
            OpenSettingsWindow(SettingsScope.Engine);
            return true;
        }
        if (action == "editor.project-settings")
        {
            OpenSettingsWindow(SettingsScope.Project);
            return true;
        }
        const string pagePrefix = "editor.settings-page:";
        if (action.StartsWith(pagePrefix, StringComparison.Ordinal))
        {
            var parts = action[pagePrefix.Length..].Split(':', 2);
            if (parts.Length == 2 && TryScope(parts[0], out var scope) &&
                _developmentSettings?.Find(scope, parts[1]) is not null)
            {
                _activeSettingsPages[scope] = parts[1];
                RefreshSettingsWindow(scope);
            }
            return true;
        }
        const string changePrefix = "editor.settings-change:";
        if (action.StartsWith(changePrefix, StringComparison.Ordinal))
        {
            var parts = action[changePrefix.Length..].Split(':', 4);
            if (parts.Length == 4 && TryScope(parts[0], out var scope))
                ApplySettingsEdit(scope, parts[1], parts[2], parts[3]);
            return true;
        }
        foreach (var operation in new[] { "save", "revert", "undo", "redo" })
        {
            var prefix = $"editor.settings-{operation}:";
            if (!action.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var parts = action[prefix.Length..].Split(':', 2);
            if (parts.Length == 2 && TryScope(parts[0], out var scope))
                ApplySettingsOperation(scope, parts[1], operation);
            return true;
        }
        if (TryHandleSettingsExtensionAction(hostId, action))
        {
            return true;
        }
        return false;
    }

    private void OpenSettingsWindow(SettingsScope scope)
    {
        EnsureActiveSettingsPage(scope);
        var hostId = ScopeHost(scope);
        if (_nativeApi.CreateDockWindow(hostId, ScopeTitle(scope)) == 0)
        {
            SetStatus($"{ScopeTitle(scope)} requires the document UI host");
            return;
        }
        _openSettingsHosts.Add(hostId);
        _nativeApi.SetHostMarkup(hostId, "dockWindowTitle", EscapeSettings(ScopeTitle(scope)));
        RefreshSettingsWindow(scope, force: true);
        SetStatus($"Opened {ScopeTitle(scope)}");
    }

    private void RefreshSettingsWindow(SettingsScope scope, bool force = false)
    {
        var hostId = ScopeHost(scope);
        if (!_openSettingsHosts.Contains(hostId) && !force) return;
        _nativeApi.SetHostMarkup(hostId, "workspace", BuildSettingsMarkup(scope));
    }

    internal string BuildSettingsMarkup(SettingsScope scope)
    {
        var pages = _developmentSettings?.Descriptors
            .Where(value => value.Attribute.Scope == scope).ToArray() ?? [];
        var markup = new StringBuilder("<div class=\"settings-window\">");
        markup.Append("<div class=\"settings-sidebar\"><div class=\"settings-title\">")
            .Append(EscapeSettings(ScopeTitle(scope))).Append("</div>");
        string? category = null;
        foreach (var page in pages)
        {
            if (!string.Equals(category, page.Category, StringComparison.Ordinal))
            {
                category = page.Category;
                markup.Append("<div class=\"settings-category\">")
                    .Append(EscapeSettings(category)).Append("</div>");
            }
            var active = _activeSettingsPages.TryGetValue(scope, out var activeId) &&
                activeId == page.Attribute.Id;
            markup.Append("<button class=\"settings-page")
                .Append(active ? " active" : string.Empty)
                .Append("\" action=\"editor.settings-page:")
                .Append(ScopeToken(scope)).Append(':')
                .Append(EscapeSettings(page.Attribute.Id)).Append("\"><span>")
                .Append(EscapeSettings(page.DisplayName)).Append("</span>");
            if (page.IsDirty) markup.Append("<span class=\"settings-dirty\">*</span>");
            markup.Append("</button>");
        }
        markup.Append("</div><div class=\"settings-content\">");
        var selected = pages.FirstOrDefault(page =>
            _activeSettingsPages.TryGetValue(scope, out var id) &&
            id == page.Attribute.Id);
        if (selected is null)
        {
            markup.Append("<div class=\"settings-empty\">No ")
                .Append(scope == SettingsScope.Engine ? "engine" : "project")
                .Append(" settings are registered.</div>");
        }
        else
        {
            AppendSettingsPage(markup, selected);
        }
        markup.Append("</div></div>");
        return markup.ToString();
    }

    private void AppendSettingsPage(StringBuilder markup,
        DevelopmentSettingsDescriptor descriptor)
    {
        markup.Append("<div id=\"settings-header\" class=\"settings-header\">")
            .Append(BuildSettingsHeader(descriptor))
            .Append("</div><div class=\"settings-fields\">");
        markup.Append(PropertyInspector.RenderProperties(PrepareSettingsPropertySource(descriptor)));
        markup.Append("</div><div id=\"settings-feedback\" class=\"settings-footer\"><span>")
            .Append(EscapeSettings(descriptor.Diagnostic ??
                (descriptor.IsDirty ? "Unsaved changes" : "Saved"))).Append("</span></div>");
    }

    private static string BuildSettingsHeader(DevelopmentSettingsDescriptor descriptor)
    {
        var markup = new StringBuilder();
        var scope = descriptor.Attribute.Scope;
        var prefix = $"{ScopeToken(scope)}:{descriptor.Attribute.Id}";
        markup.Append("<div><div class=\"settings-heading\">")
            .Append(EscapeSettings(descriptor.DisplayName))
            .Append("</div><div class=\"settings-id\">")
            .Append(EscapeSettings(descriptor.Attribute.Id)).Append(" @ ")
            .Append(descriptor.Attribute.SchemaVersion).Append("</div></div>")
            .Append("<div class=\"grow\" />")
            .Append(SettingsButton("Undo", "undo", prefix, descriptor.Undo.Count == 0))
            .Append(SettingsButton("Redo", "redo", prefix, descriptor.Redo.Count == 0))
            .Append(SettingsButton("Revert", "revert", prefix, !descriptor.IsDirty))
            .Append(SettingsButton("Save", "save", prefix,
                !descriptor.IsDirty || descriptor.Path is null, primary: true));
        return markup.ToString();
    }

    private void AppendSettingsFields(StringBuilder Markup,
        DevelopmentSettingsDescriptor Descriptor, object Owner,
        IReadOnlyList<DevelopmentSettingField> Fields, string ParentPath, int Depth)
    {
        foreach (var Field in Fields)
        {
            AppendSingleSettingField(Markup, Descriptor, Owner, Field, ParentPath, Depth);
        }
    }

    private void AppendSingleSettingField(
        StringBuilder Markup,
        DevelopmentSettingsDescriptor Descriptor,
        object Owner,
        DevelopmentSettingField Field,
        string ParentPath,
        int Depth)
    {
        var Path = ParentPath.Length == 0 ? Field.Attribute.Id :
            ParentPath + "/" + Field.Attribute.Id;
        var Value = Field.Property.GetValue(Owner);
        var Type = Nullable.GetUnderlyingType(Field.Property.PropertyType) ??
            Field.Property.PropertyType;
        var Label = string.IsNullOrWhiteSpace(Field.Attribute.DisplayName)
            ? Field.Property.Name : Field.Attribute.DisplayName!;
        var NumericValue = IsSettingsNumericType(Type)
            ? System.Text.Json.Nodes.JsonNode.Parse(_developmentSettings!.EditorValue(Type, Value))
            : null;
        if (NumericValue is not null)
        {
            Markup.Append(BuildSettingsNumericValue(Descriptor, Path, Array.Empty<string>(),
                Label, Type, NumericValue, NumericValue, "setting-" + Path));
            return;
        }
        if (MapEditing.ValueType(Type) is not null)
        {
            var SerializedValue = System.Text.Json.Nodes.JsonNode.Parse(
                _developmentSettings!.EditorValue(Type, Value));
            Markup.Append(BuildSettingsMap(Descriptor, Path, Label, Type,
                SerializedValue, SerializedValue, Array.Empty<string>()));
            return;
        }
        if (CollectionEditing.ElementType(Type) is not null)
        {
            var SerializedValue = System.Text.Json.Nodes.JsonNode.Parse(_developmentSettings!.EditorValue(Type, Value));
            Markup.Append(BuildSettingsCollection(Descriptor, Path, Label, Type, SerializedValue,
                SerializedValue, Array.Empty<string>()));
            return;
        }
        if (IsSettingsObject(Type) && Value is not null)
        {
            Markup.Append(BuildSettingsStructure(Descriptor, Path,
                Array.Empty<string>(), Label, () =>
                {
                    var Members = new StringBuilder();
                    AppendSettingsFields(Members, Descriptor, Value,
                        GetSettingFields(Type), Path, Depth + 1);
                    return Members.ToString();
                }));
            return;
        }
        var Control = string.Empty;
        var Action = $"editor.settings-change:{ScopeToken(Descriptor.Attribute.Scope)}:" +
            $"{Descriptor.Attribute.Id}:{Path}:";
        if (Type == typeof(bool) && Nullable.GetUnderlyingType(Field.Property.PropertyType) is null)
        {
            var Enabled = Value is true;
            Control = SharpEngine.UI.UiValueEditors.BooleanInput("setting-" + Path, Enabled, Action + (Enabled ? "false" : "true"));
        }
        else if (Type.IsEnum && Nullable.GetUnderlyingType(Field.Property.PropertyType) is null)
        {
            var Names = Enum.GetNames(Type);
            var Current = Value?.ToString() ?? Names[0];
            Control = SharpEngine.UI.UiValueEditors.ChoiceInput("setting-" + Path, Current,
                Names.Select(Name => (Name, Name)), Action);
        }
        else
        {
            Control = SharpEngine.UI.UiValueEditors.Input(new SharpEngine.UI.UiValueInput("setting-" + Path,
                _developmentSettings!.EditorValue(Field.Property.PropertyType, Value), Action));
        }
        Markup.Append(SharpEngine.UI.UiValueEditors.Field(Label, Control, Field.Attribute.Description));
    }

    private sealed class SettingsPropertyTreeSource : IPropertyTreeDataSource
    {
        private readonly EditorRuntime Runtime;
        private DevelopmentSettingsDescriptor? CurrentDescriptor;
        private string CachedSourceId = string.Empty;

        public SettingsPropertyTreeSource(EditorRuntime Runtime)
        {
            this.Runtime = Runtime;
        }

        public void Bind(DevelopmentSettingsDescriptor Descriptor)
        {
            CurrentDescriptor = Descriptor;
            CachedSourceId = "settings:" + ScopeToken(Descriptor.Attribute.Scope) + ":" + Descriptor.Attribute.Id;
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
                return Runtime.SettingsInspectorRevision;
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
                return CurrentDescriptor;
            }
        }

        public object? AssetStamp
        {
            get
            {
                return null;
            }
        }

        public string ViewStamp
        {
            get
            {
                return string.Empty;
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
            if (CurrentDescriptor is null || Runtime._developmentSettings is null)
            {
                return Array.Empty<PropertyNodeDescriptor>();
            }
            var Nodes = new List<PropertyNodeDescriptor>(CurrentDescriptor.Fields.Count);
            for (var Index = 0; Index < CurrentDescriptor.Fields.Count; Index++)
            {
                var Field = CurrentDescriptor.Fields[Index];
                var FieldPath = Field.Attribute.Id;
                var Label = string.IsNullOrWhiteSpace(Field.Attribute.DisplayName)
                    ? Field.Property.Name
                    : Field.Attribute.DisplayName!;
                var PropertyType = Nullable.GetUnderlyingType(Field.Property.PropertyType) ?? Field.Property.PropertyType;
                var Value = Field.Property.GetValue(CurrentDescriptor.Current);
                var Kind = ClassifyKind(PropertyType, Value);
                var ElementId = "setting-" + FieldPath;
                if (Kind == PropertyNodeKind.Collection)
                {
                    ElementId = "setting-collection-" + Uri.EscapeDataString(
                        CurrentDescriptor.Attribute.Scope + ":" + CurrentDescriptor.Attribute.Id + ":" + FieldPath + ":");
                }
                else if (Kind == PropertyNodeKind.Struct)
                {
                    ElementId = "setting-struct-" + Uri.EscapeDataString(
                        CurrentDescriptor.Attribute.Scope + ":" + CurrentDescriptor.Attribute.Id + ":" + FieldPath + ":[]");
                }
                else if (Kind == PropertyNodeKind.Map)
                {
                    ElementId = "setting-map-" + Uri.EscapeDataString(
                        SettingsMapViewId(CurrentDescriptor.Attribute.Scope, CurrentDescriptor.Attribute.Id, FieldPath, Array.Empty<string>()));
                }
                var JsonText = Runtime._developmentSettings.EditorValue(Field.Property.PropertyType, Value);
                System.Text.Json.Nodes.JsonNode? JsonValueNode = PropertyType == typeof(string) || PropertyType.IsEnum
                    ? System.Text.Json.Nodes.JsonValue.Create(JsonText)
                    : System.Text.Json.Nodes.JsonNode.Parse(JsonText);
                var Attributes = Field.Property.GetCustomAttributes(true).OfType<Attribute>().ToArray();
                Nodes.Add(new PropertyNodeDescriptor(
                    CachedSourceId,
                    FieldPath,
                    FieldPath,
                    Label,
                    PropertyType,
                    Kind,
                    ElementId,
                    JsonValueNode,
                    false,
                    Description: Field.Attribute.Description,
                    Attributes: Attributes,
                    Tag: Field));
            }
            return Nodes;
        }

        public string RenderDefaultNode(PropertyNodeDescriptor Node)
        {
            if (CurrentDescriptor is null || Node.Tag is not DevelopmentSettingField Field)
            {
                return string.Empty;
            }
            var Markup = new StringBuilder();
            Runtime.AppendSingleSettingField(Markup, CurrentDescriptor, CurrentDescriptor.Current, Field, string.Empty, 0);
            return Markup.ToString();
        }

        public bool TryHandleDefaultAction(string Action)
        {
            return false;
        }

        private static PropertyNodeKind ClassifyKind(Type PropertyType, object? Value)
        {
            if (PropertyType == typeof(SharpEngine.Components.Color))
            {
                return PropertyNodeKind.Color;
            }
            if (IsSettingsNumericType(PropertyType))
            {
                return PropertyNodeKind.Vector;
            }
            if (MapEditing.ValueType(PropertyType) is not null)
            {
                return PropertyNodeKind.Map;
            }
            if (CollectionEditing.ElementType(PropertyType) is not null)
            {
                return PropertyNodeKind.Collection;
            }
            if (IsSettingsObject(PropertyType) && Value is not null)
            {
                return PropertyNodeKind.Struct;
            }
            if (PropertyType == typeof(bool))
            {
                return PropertyNodeKind.Boolean;
            }
            if (PropertyType.IsEnum)
            {
                return PropertyNodeKind.Enum;
            }
            if (PropertyType == typeof(string))
            {
                return PropertyNodeKind.String;
            }
            if (PropertyType.IsPrimitive && PropertyType != typeof(char) || PropertyType == typeof(decimal))
            {
                return PropertyNodeKind.Number;
            }
            return PropertyNodeKind.Custom;
        }
    }

    private SettingsPropertyTreeSource PrepareSettingsPropertySource(DevelopmentSettingsDescriptor Descriptor)
    {
        SettingsTreeSource ??= new SettingsPropertyTreeSource(this);
        SettingsTreeSource.Bind(Descriptor);
        return SettingsTreeSource;
    }

    private bool TryHandleSettingsExtensionAction(string HostId, string Action)
    {
        var HasScope = TryScopeFromHost(HostId, out var Scope);
        if (!HasScope || _developmentSettings is null)
        {
            return false;
        }
        var HasPage = _activeSettingsPages.TryGetValue(Scope, out var PageId);
        if (!HasPage || PageId is null)
        {
            return false;
        }
        var Descriptor = _developmentSettings.Find(Scope, PageId);
        if (Descriptor is null)
        {
            return false;
        }
        var Source = PrepareSettingsPropertySource(Descriptor);
        if (!PropertyInspector.TryHandleAction(Source, Action))
        {
            return false;
        }
        SettingsInspectorRevision++;
        RefreshSettingsWindow(Scope);
        return true;
    }

    private void ApplySettingsEdit(SettingsScope scope, string id,
        string path, string value)
    {
        var error = "Development Settings are not initialized";
        if (_developmentSettings is null ||
            !_developmentSettings.TrySet(scope, id, path, value, out error))
        {
            SetStatus($"Settings change rejected: {error}");
            _nativeApi.SetHostMarkup(ScopeHost(scope), "settings-feedback", $"<span>{EscapeSettings(error)}</span>");
            return;
        }
        // Keep the input element alive while RmlUi is processing its Change event.
        // Replacing the whole document here loses focus and the remaining typed text.
        var descriptor = _developmentSettings.Find(scope, id)!;
        SettingsInspectorRevision++;
        _nativeApi.SetHostMarkup(ScopeHost(scope), "settings-header", BuildSettingsHeader(descriptor));
        _nativeApi.SetHostMarkup(ScopeHost(scope), "settings-feedback",
            descriptor.IsDirty ? "<span>Unsaved changes</span>" : "<span>Saved</span>");
        var fieldType = descriptor.Type;
        foreach (var segment in path.Split('/'))
            fieldType = GetSettingFields(fieldType).First(field => field.Attribute.Id == segment)
                .Property.PropertyType;
        if (fieldType == typeof(bool) || fieldType.IsEnum)
        {
            RefreshSettingsWindow(scope);
        }
        if (scope == SettingsScope.Engine)
        {
            // Engine shortcuts and navigation bind the live input context immediately.
            ApplyEngineShortcuts();
            RefreshViewportModeUi();
        }
        MarkExtensionUiDirty();
        SetStatus($"{ScopeTitle(scope)} changed · {id}/{path}");
    }

    private void ApplySettingsOperation(SettingsScope scope, string id,
        string operation)
    {
        if (_developmentSettings is null) return;
        var saveError = string.Empty;
        bool success;
        try
        {
            success = operation switch
            {
                "save" => _developmentSettings.Save(scope, id, out saveError),
                "revert" => _developmentSettings.Revert(scope, id),
                "undo" => _developmentSettings.Undo(scope, id),
                "redo" => _developmentSettings.Redo(scope, id),
                _ => false,
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            InvalidDataException or JsonException or InvalidOperationException or FormatException)
        {
            _nativeApi.SetHostMarkup(ScopeHost(scope), "settings-feedback",
                $"<span>{EscapeSettings(exception.Message)}</span>");
            SetStatus($"Settings operation failed: {exception.Message}");
            return;
        }
        if (operation == "save" && !success)
        {
            SetStatus($"Settings could not be saved: {saveError}");
            _nativeApi.SetHostMarkup(ScopeHost(scope), "settings-feedback", $"<span>{EscapeSettings(saveError)}</span>");
            return;
        }
        SettingsInspectorRevision++;
        RefreshSettingsWindow(scope);
        MarkExtensionUiDirty();
        SetStatus(success ? $"{ScopeTitle(scope)} {operation} complete" :
            $"Nothing to {operation} in {ScopeTitle(scope)}");
    }

    private void EnsureActiveSettingsPage(SettingsScope scope)
    {
        if (_developmentSettings is null) return;
        if (_activeSettingsPages.TryGetValue(scope, out var id) &&
            _developmentSettings.Find(scope, id) is not null) return;
        var first = _developmentSettings.Descriptors.FirstOrDefault(value =>
            value.Attribute.Scope == scope);
        if (first is not null) _activeSettingsPages[scope] = first.Attribute.Id;
        else _activeSettingsPages.Remove(scope);
    }

    private static IReadOnlyList<DevelopmentSettingField> GetSettingFields(Type type) =>
        type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Select(property => new
            {
                Property = property,
                Attribute = property.GetCustomAttribute<SettingAttribute>(inherit: true),
            })
            .Where(value => value.Attribute is not null)
            .Select(value => new DevelopmentSettingField(value.Property, value.Attribute!))
            .OrderBy(value => value.Attribute.Order)
            .ThenBy(value => value.Attribute.Id, StringComparer.Ordinal).ToArray();

    private static bool IsSettingsObject(Type type) =>
        !type.IsPrimitive && !type.IsEnum && type != typeof(string) &&
        type != typeof(decimal) && type != typeof(Guid) &&
        type != typeof(DateTime) && type != typeof(DateTimeOffset) &&
        type != typeof(TimeSpan) && type != typeof(Uri) &&
        !type.IsArray && !typeof(System.Collections.IList).IsAssignableFrom(type) &&
        !typeof(System.Collections.IDictionary).IsAssignableFrom(type);

    private static string SettingsButton(string label, string operation,
        string prefix, bool disabled, bool primary = false) =>
        $"<button id=\"settings-{operation}\" class=\"settings-action{(primary ? " primary" : string.Empty)}" +
        $"{(disabled ? " disabled\" disabled=\"true" : string.Empty)}\" " +
        $"action=\"editor.settings-{operation}:{prefix}\">{label}</button>";

    private static string ScopeHost(SettingsScope scope) => scope == SettingsScope.Engine
        ? EngineSettingsHostId : ProjectSettingsHostId;
    private static string ScopeTitle(SettingsScope scope) => scope == SettingsScope.Engine
        ? "Engine Settings" : "Project Settings";
    private static string ScopeToken(SettingsScope scope) => scope == SettingsScope.Engine
        ? "engine" : "project";
    private static bool TryScopeFromHost(string hostId, out SettingsScope scope)
    {
        if (hostId == EngineSettingsHostId) { scope = SettingsScope.Engine; return true; }
        if (hostId == ProjectSettingsHostId) { scope = SettingsScope.Project; return true; }
        scope = default;
        return false;
    }
    private static bool TryScope(string value, out SettingsScope scope)
    {
        if (value == "engine") { scope = SettingsScope.Engine; return true; }
        if (value == "project") { scope = SettingsScope.Project; return true; }
        scope = default;
        return false;
    }
    private static string EscapeSettings(string value) => WebUtility.HtmlEncode(value);
    private static string EscapeAttribute(string value) => WebUtility.HtmlEncode(value);
}
