using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SharpEngine.Assets;
using SharpEngine.Modules;

namespace SharpEngine.UI;

internal sealed class UiRuntimeService : IUiRuntime
{
    private readonly Dictionary<string, UiViewModelContract> Contracts =
        new(StringComparer.Ordinal);
    private readonly List<UiResolvedScreenEntry> ScreenStack = new();
    private IUiScreenHost? ScreenHost;
    private AssetRegistry? Assets;
    private int NextScreenOrder;
    private readonly int OwnerThread = Environment.CurrentManagedThreadId;

    public IReadOnlyList<UiViewModelContract> ViewModelContracts
    {
        get
        {
            var Merged = new Dictionary<string, UiViewModelContract>(StringComparer.Ordinal);
            foreach (var Item in UiViewModelRegistry.AllContracts())
            {
                Merged[Item.Key] = Item;
            }
            lock (Contracts)
            {
                foreach (var Pair in Contracts)
                {
                    Merged[Pair.Key] = Pair.Value;
                }
            }
            return Merged.Values.OrderBy(Value => Value.Key, StringComparer.Ordinal).ToArray();
        }
    }

    public string? ActiveScreenId
    {
        get
        {
            CheckThread();
            var Top = GetTopmostEntry();
            return Top?.Request.AssetId;
        }
    }

    public IReadOnlyList<UiActiveScreenLayerInfo> ActiveScreens
    {
        get
        {
            CheckThread();
            return GetOrderedEntries()
                .Select(Entry => new UiActiveScreenLayerInfo(
                    Entry.ScreenKey,
                    Entry.Request.AssetId,
                    Entry.Request.Layer,
                    Entry.Request.Layer == UiScreenLayer.Modal || Entry.Request.ModalBlockInput,
                    Entry.Document.ViewModelContract,
                    Entry.Order))
                .ToArray();
        }
    }

    public bool HasModalScreen
    {
        get
        {
            CheckThread();
            for (var Index = 0; Index < ScreenStack.Count; Index++)
            {
                var Entry = ScreenStack[Index];
                if (Entry.Request.Layer == UiScreenLayer.Modal || Entry.Request.ModalBlockInput)
                {
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>Binds the native presentation and asset source. Called once by the host
    /// that owns the UI shell, before project Modules start.</summary>
    internal void AttachScreenHost(IUiScreenHost? ScreenHost, AssetRegistry? Assets)
    {
        CheckThread();
        this.ScreenHost = ScreenHost;
        this.Assets = Assets;
        if (this.ScreenHost is not null && this.Assets is not null && ScreenStack.Count > 0)
        {
            _ = SyncHost(out _);
        }
    }

    internal void UpdateAssets(AssetRegistry? Assets)
    {
        CheckThread();
        this.Assets = Assets;
    }

    internal IReadOnlyList<UiResolvedScreenEntry> CaptureStackSnapshot()
    {
        CheckThread();
        return ScreenStack.ToArray();
    }

    internal void RestoreStackSnapshot(IReadOnlyList<UiResolvedScreenEntry> Snapshot)
    {
        CheckThread();
        ArgumentNullException.ThrowIfNull(Snapshot);
        ScreenStack.Clear();
        for (var Index = 0; Index < Snapshot.Count; Index++)
        {
            ScreenStack.Add(Snapshot[Index]);
        }
        if (ScreenHost is null || Assets is null)
        {
            return;
        }
        _ = SyncHost(out _);
    }

    public UiScreenResult ShowScreen(string AssetId)
    {
        return ShowScreen(new UiScreenRequest(AssetId ?? string.Empty));
    }

    public UiScreenResult ShowScreen(string AssetId, object? ViewModel)
    {
        return ShowScreen(new UiScreenRequest(AssetId ?? string.Empty, ViewModel: ViewModel));
    }

    public UiScreenResult ShowScreen(UiScreenRequest Request)
    {
        CheckThread();
        ArgumentNullException.ThrowIfNull(Request);
        return PresentOrPush(Request, ReplaceLayer: true);
    }

    public UiScreenResult PushScreen(
        string AssetId,
        object? ViewModel = null,
        UiScreenLayer Layer = UiScreenLayer.Modal,
        string? ScreenKey = null,
        bool? ModalBlockInput = null,
        string? ModalBackdropColor = null)
    {
        var BlockInput = ModalBlockInput ?? (Layer == UiScreenLayer.Modal);
        return PushScreen(new UiScreenRequest(
            AssetId ?? string.Empty,
            ViewModel: ViewModel,
            Layer: Layer,
            ScreenKey: ScreenKey,
            ModalBlockInput: BlockInput,
            ModalBackdropColor: ModalBackdropColor));
    }

    public UiScreenResult PushScreen(UiScreenRequest Request)
    {
        CheckThread();
        ArgumentNullException.ThrowIfNull(Request);
        return PresentOrPush(Request, ReplaceLayer: false);
    }

    public UiScreenResult PopScreen(string? ScreenKey = null)
    {
        CheckThread();
        if (ScreenStack.Count == 0)
        {
            return new(false, "UI_NO_ACTIVE_SCREEN", ScreenKey, "No active UI screens to pop");
        }

        UiResolvedScreenEntry? Target = null;
        if (!string.IsNullOrWhiteSpace(ScreenKey))
        {
            var NormalizedKey = ScreenKey.Trim();
            for (var Index = ScreenStack.Count - 1; Index >= 0; Index--)
            {
                if (string.Equals(ScreenStack[Index].ScreenKey, NormalizedKey, StringComparison.Ordinal))
                {
                    Target = ScreenStack[Index];
                    ScreenStack.RemoveAt(Index);
                    break;
                }
            }
            if (Target is null)
            {
                return new(false, "UI_NO_ACTIVE_SCREEN", NormalizedKey,
                    $"No active UI screen found for key '{NormalizedKey}'");
            }
        }
        else
        {
            var Ordered = GetOrderedEntries();
            for (var Index = Ordered.Count - 1; Index >= 0; Index--)
            {
                if (Ordered[Index].Request.Layer > UiScreenLayer.Hud)
                {
                    Target = Ordered[Index];
                    break;
                }
            }
            if (Target is null)
            {
                Target = Ordered[Ordered.Count - 1];
            }
            ScreenStack.Remove(Target);
        }

        string SyncError;
        if (!SyncHost(out SyncError) && ScreenHost is not null)
        {
            return new(false, "UI_SCREEN_PRESENT_FAILED", Target.Request.AssetId,
                SyncError.Length == 0 ? "Could not update UI screen stack" : SyncError);
        }
        return new(true, "UI_SCREEN_HIDDEN", Target.Request.AssetId, $"Popped {Target.ScreenKey}");
    }

    public UiScreenResult ClearLayer(UiScreenLayer Layer)
    {
        CheckThread();
        var RemovedCount = ScreenStack.RemoveAll(Entry => Entry.Request.Layer == Layer);
        if (RemovedCount == 0)
        {
            return new(false, "UI_NO_ACTIVE_SCREEN", null, $"No active UI screens in layer '{Layer}'");
        }
        string SyncError;
        if (!SyncHost(out SyncError) && ScreenHost is not null)
        {
            return new(false, "UI_SCREEN_PRESENT_FAILED", null,
                SyncError.Length == 0 ? "Could not clear UI layer" : SyncError);
        }
        return new(true, "UI_SCREEN_HIDDEN", null, $"Cleared {RemovedCount} screen(s) from layer {Layer}");
    }

    internal void Tick(float DeltaSeconds, float Width, float Height)
    {
        CheckThread();
        ScreenHost?.Tick(DeltaSeconds, Width, Height);
    }

    public bool HandleScreenAction(string Action)
    {
        CheckThread();
        var ActiveEntry = GetTopmostEntry();
        if (ScreenHost is null || ActiveEntry is null ||
            ActiveEntry.Request.Parts is not { Count: > 0 } Parts ||
            string.IsNullOrWhiteSpace(Action))
        {
            return false;
        }
        var Handled = false;
        foreach (var Part in Parts.Values.OfType<IUiActionHandler>())
        {
            if (Part.TryHandleAction(Action))
            {
                Handled = true;
                break;
            }
        }
        if (!Handled)
        {
            return false;
        }
        // A part changed its own per-use state; recompose so the presented document
        // shows it. Recomposing never mutates the shared definition.
        var Refresh = PushScreen(ActiveEntry.Request with
        {
            ScreenKey = ActiveEntry.ScreenKey,
        });
        return Refresh.Success;
    }

    public void ClearScreen()
    {
        CheckThread();
        var HadEntries = ScreenStack.Count > 0;
        ScreenStack.Clear();
        if (ScreenHost is null || !HadEntries)
        {
            return;
        }
        _ = ScreenHost.ClearDocument();
    }

    private UiScreenResult PresentOrPush(UiScreenRequest Request, bool ReplaceLayer)
    {
        var Requested = (Request.AssetId ?? string.Empty).Trim();
        if (Requested.Length == 0)
        {
            return new(false, "UI_SCREEN_ASSET_INVALID", null,
                "A UI screen asset id is required");
        }
        if (ScreenHost is null || Assets is null)
        {
            return new(false, "UI_SCREEN_UNAVAILABLE", Requested,
                "This host does not present runtime UI screens");
        }

        var Asset = Assets.Find(Requested);
        if (Asset is null)
        {
            return new(false, "UI_SCREEN_ASSET_MISSING", Requested,
                $"UI screen asset '{Requested}' is not registered");
        }

        var PathValue = Assets.ResolvePath(Asset);
        if (PathValue is null || !File.Exists(PathValue))
        {
            return new(false, "UI_SCREEN_FILE_MISSING", Asset.Id,
                $"UI screen source for '{Asset.Id}' is missing");
        }

        if (!Asset.Type.Equals("UiDocument", StringComparison.OrdinalIgnoreCase))
        {
            return new(false, "UI_ASSET_TYPE_UNSUPPORTED", Asset.Id,
                $"Asset type '{Asset.Type}' is not a supported retained UiDocument screen");
        }

        UiDocumentAsset Package;
        try
        {
            Package = UiDocumentAsset.Load(PathValue);
        }
        catch (Exception Error) when (Error is InvalidDataException or IOException or
            UnauthorizedAccessException or JsonException)
        {
            return new(false, "UI_SCREEN_INVALID", Asset.Id, Error.Message);
        }

        var NormalizedRequest = Request with
        {
            AssetId = Asset.Id,
        };
        var Order = NextScreenOrder++;
        string EffectiveKey;
        if (!string.IsNullOrWhiteSpace(NormalizedRequest.ScreenKey))
        {
            EffectiveKey = NormalizedRequest.ScreenKey.Trim();
        }
        else if (ReplaceLayer)
        {
            EffectiveKey = $"layer:{NormalizedRequest.Layer}";
        }
        else
        {
            EffectiveKey = $"{NormalizedRequest.Layer}:{Asset.Id}:{Order}";
        }

        var Entry = new UiResolvedScreenEntry(EffectiveKey, Package, NormalizedRequest, Order);
        var Backup = ScreenStack.ToArray();

        if (ReplaceLayer)
        {
            ScreenStack.RemoveAll(Existing => Existing.Request.Layer == NormalizedRequest.Layer);
        }
        else
        {
            ScreenStack.RemoveAll(Existing => string.Equals(Existing.ScreenKey, EffectiveKey, StringComparison.Ordinal));
        }
        ScreenStack.Add(Entry);

        string Message;
        if (!SyncHost(out Message))
        {
            ScreenStack.Clear();
            ScreenStack.AddRange(Backup);
            return new(false, "UI_SCREEN_PRESENT_FAILED", Asset.Id,
                Message.Length == 0 ? "The UI document could not be presented" : Message);
        }

        return new(true, "UI_SCREEN_SHOWN", Asset.Id, $"Presenting {Asset.Name}");
    }

    private bool SyncHost(out string Message)
    {
        Message = string.Empty;
        if (ScreenHost is null || Assets is null)
        {
            return false;
        }
        var Ordered = GetOrderedEntries();
        if (Ordered.Count == 0)
        {
            if (ScreenHost is IUiLayeredScreenHost LayeredEmpty)
            {
                return LayeredEmpty.SyncScreenStack(Ordered, Assets, out Message);
            }
            return ScreenHost.ClearDocument();
        }

        if (ScreenHost is IUiLayeredScreenHost LayeredHost)
        {
            return LayeredHost.SyncScreenStack(Ordered, Assets, out Message);
        }

        var Top = Ordered[Ordered.Count - 1];
        return ScreenHost.PresentScreen(Top.Document, Assets, Top.Request, out Message);
    }

    private List<UiResolvedScreenEntry> GetOrderedEntries()
    {
        return ScreenStack
            .OrderBy(Entry => (int)Entry.Request.Layer)
            .ThenBy(Entry => Entry.Order)
            .ToList();
    }

    private UiResolvedScreenEntry? GetTopmostEntry()
    {
        if (ScreenStack.Count == 0)
        {
            return null;
        }
        UiResolvedScreenEntry Best = ScreenStack[0];
        for (var Index = 1; Index < ScreenStack.Count; Index++)
        {
            var Candidate = ScreenStack[Index];
            if ((int)Candidate.Request.Layer > (int)Best.Request.Layer ||
                (Candidate.Request.Layer == Best.Request.Layer && Candidate.Order > Best.Order))
            {
                Best = Candidate;
            }
        }
        return Best;
    }

    private void CheckThread()
    {
        if (Environment.CurrentManagedThreadId != OwnerThread)
        {
            throw new InvalidOperationException(
                "Runtime UI operations must run on the engine thread");
        }
    }

    public IDisposable RegisterViewModel<T>(string Id, int Version) where T : class
    {
        var Normalized = (Id ?? string.Empty).Trim();
        if (!Regex.IsMatch(Normalized, "^[a-z][a-z0-9]*(?:[.-][a-z0-9]+)*$",
                RegexOptions.CultureInvariant))
        {
            throw new ArgumentException(
                "UI ViewModel IDs use lower-case dot or dash separated tokens", nameof(Id));
        }
        if (Version <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(Version),
                "UI ViewModel versions are positive integers");
        }
        var Key = $"{Normalized}@{Version}";
        UiViewModelContract? Existing;
        var HasGenerated = UiViewModelRegistry.TryGetContract(Key, out Existing);
        var Schema = HasGenerated && Existing is not null ? Existing.JsonSchema : BuildSchema(typeof(T));
        var Contract = new UiViewModelContract(Normalized, Version,
            typeof(T).FullName ?? typeof(T).Name, Schema);
        lock (Contracts)
        {
            if (!Contracts.TryAdd(Contract.Key, Contract))
            {
                throw new InvalidOperationException(
                    $"UI ViewModel contract '{Contract.Key}' is already registered");
            }
        }
        UiViewModelRegistry.RegisterContract(Contract);
        return ModuleRegistrationScope.Track(new Registration(() =>
        {
            lock (Contracts)
            {
                UiViewModelContract? Current;
                if (Contracts.TryGetValue(Contract.Key, out Current) &&
                    ReferenceEquals(Current, Contract))
                {
                    Contracts.Remove(Contract.Key);
                }
            }
        }));
    }

    private static string BuildSchema(Type type)
    {
        var schema = SchemaFor(type, new HashSet<Type>());
        schema["$schema"] = "https://json-schema.org/draft/2020-12/schema";
        schema["title"] = type.Name;
        return schema.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static JsonObject SchemaFor(Type source, HashSet<Type> visiting)
    {
        var type = Nullable.GetUnderlyingType(source) ?? source;
        if (type == typeof(string) || type == typeof(char) || type == typeof(Guid))
            return new JsonObject { ["type"] = "string" };
        if (type == typeof(bool)) return new JsonObject { ["type"] = "boolean" };
        if (type.IsEnum)
            return new JsonObject
            {
                ["type"] = "string",
                ["enum"] = new JsonArray(Enum.GetNames(type)
                    .Select(name => (JsonNode?)JsonValue.Create(name)).ToArray()),
            };
        if (type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) ||
            type == typeof(ushort) || type == typeof(int) || type == typeof(uint) ||
            type == typeof(long) || type == typeof(ulong))
            return new JsonObject { ["type"] = "integer" };
        if (type == typeof(float) || type == typeof(double) || type == typeof(decimal))
            return new JsonObject { ["type"] = "number" };
        var enumerable = type != typeof(string) && typeof(IEnumerable).IsAssignableFrom(type);
        if (enumerable)
        {
            var itemType = type.IsArray ? type.GetElementType() :
                type.GetInterfaces().Append(type)
                    .FirstOrDefault(candidate => candidate.IsGenericType &&
                        candidate.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                    ?.GetGenericArguments()[0];
            return new JsonObject
            {
                ["type"] = "array",
                ["items"] = itemType is null
                    ? new JsonObject() : SchemaFor(itemType, visiting),
            };
        }
        if (!visiting.Add(type))
            throw new InvalidOperationException(
                $"UI ViewModel '{type.FullName}' contains a recursive property graph");
        var properties = new JsonObject();
        foreach (var property in type.GetProperties(BindingFlags.Instance |
                     BindingFlags.Public).Where(value => value.GetMethod?.IsPublic == true &&
                     value.GetIndexParameters().Length == 0).OrderBy(value => value.Name,
                     StringComparer.Ordinal))
            properties[JsonNamingPolicy.CamelCase.ConvertName(property.Name)] =
                SchemaFor(property.PropertyType, visiting);
        visiting.Remove(type);
        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["additionalProperties"] = false,
        };
    }

    private sealed class Registration(Action dispose) : IDisposable
    {
        private Action? _dispose = dispose;
        public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
    }
}
