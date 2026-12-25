using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Editor.Layout;
using SharpEngine.UI;

namespace SharpEngine.Editor;

internal sealed class MaterialAssetEditorInstance : IAssetEditorInstance
{
    private static readonly (string Id, string Label)[] BlendModeOptions =
    [
        (nameof(MaterialBlendMode.Opaque), nameof(MaterialBlendMode.Opaque)),
        (nameof(MaterialBlendMode.AlphaBlend), nameof(MaterialBlendMode.AlphaBlend)),
        (nameof(MaterialBlendMode.Additive), nameof(MaterialBlendMode.Additive)),
    ];

    private readonly EditorAssetOpenContext Context;
    private readonly JsonAssetAuthoringDocument Document;
    private readonly Viewport3D Viewport;
    private readonly AssetEditorRetainedPaneSet RetainedPanes;
    private MaterialAssetDescription Material = null!;

    public MaterialAssetEditorInstance(EditorAssetOpenContext Context)
    {
        this.Context = Context;
        Document = new JsonAssetAuthoringDocument(Context.Asset, Context.Path,
            Validate);
        RefreshAsset();
        var Assets = Context.Runtime.Assets ?? throw new InvalidOperationException(
            "Asset registry is unavailable");
        var PreviewSphere = AssetContent.LoadStaticMesh(Assets, "engine://meshes/sphere");
        Viewport = new Viewport3D("materialPreviewViewport", "asset-material-preview");
        Viewport.AddContent(new MaterialPreviewContent("material:" + Context.Asset.Id, PreviewSphere,
            () => Material, Assets));
        Viewport.Frame(PreviewSphere.Positions.Select(Position =>
            new Vector3(Position.X, Position.Y, Position.Z)));

        RetainedPanes = new AssetEditorRetainedPaneSet(Context, "material-editor");
        RetainedPanes.RegisterPane("details", BuildDetailsSignature, RebuildDetailsPane, 340.0f, 540.0f);
        RetainedPanes.RegisterPane("source", BuildSourceSignature, RebuildSourcePane, 640.0f, 240.0f);
        RetainedPanes.RegisterPane("diagnostics", BuildDiagnosticsSignature, RebuildDiagnosticsPane, 640.0f, 220.0f);
        RetainedPanes.SyncAll(Force: true);
    }

    public AssetDescriptor Asset
    {
        get
        {
            return Context.Asset;
        }
    }

    public string EditorId
    {
        get
        {
            return "material-editor";
        }
    }

    public string Title
    {
        get
        {
            return Asset.Name;
        }
    }

    public string PrimaryPaneId
    {
        get
        {
            return "preview";
        }
    }

    public bool IsDirty
    {
        get
        {
            return Document.IsDirty;
        }
    }

    public bool IsReadOnly
    {
        get
        {
            return Document.IsReadOnly;
        }
    }

    public IReadOnlyList<AssetEditorPaneDefinition> Panes
    {
        get;
    } =
    [
        new("preview", "Preview", false),
        new("details", "Details"),
        new("source", "Source"),
        new("diagnostics", "Diagnostics"),
    ];

    public IReadOnlyList<AssetEditorCommandDefinition> Commands
    {
        get;
    } =
    [
        new("undo", "Undo", "Edit", 100, "reset", true),
        new("redo", "Redo", "Edit", 110, "reset", true),
    ];

    internal UiHost? GetPaneUiHost(string PaneId)
    {
        return RetainedPanes.GetHost(PaneId);
    }

    public EditorLayoutDocument CreateDefaultLayout()
    {
        return AssetEditorInstanceUtilities.CreatePreviewLayout("preview", "details",
            "source", "diagnostics");
    }

    public bool CanExecuteCommand(string CommandId)
    {
        return CommandId switch
        {
            "undo" => !IsReadOnly && Document.CanUndo,
            "redo" => !IsReadOnly && Document.CanRedo,
            _ => false,
        };
    }

    public void ExecuteCommand(string CommandId)
    {
        var Changed = CommandId == "undo" ? Document.Undo() :
            CommandId == "redo" && Document.Redo();
        if (Changed)
        {
            RefreshAsset();
            RetainedPanes.SyncAll();
        }
    }

    public bool TryHandleAction(string Action)
    {
        if (Viewport.TryHandleAction(Action))
        {
            return true;
        }
        const string Prefix = "editor.material-field:";
        if (!Action.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var Payload = Action[Prefix.Length..];
        var Separator = Payload.IndexOf(':');
        if (Separator <= 0)
        {
            return true;
        }
        var Field = Payload[..Separator];
        var Value = Payload[(Separator + 1)..].Trim();
        ApplyField(Field, Value);
        return true;
    }

    public string BuildPaneMarkup(string PaneId)
    {
        return PaneId switch
        {
            "preview" => Viewport.BuildMarkup(Material.Name + " · " + Material.Shader),
            "details" => RetainedPanes.BuildViewportMarkup("details"),
            "source" => RetainedPanes.BuildViewportMarkup("source"),
            "diagnostics" => RetainedPanes.BuildViewportMarkup("diagnostics"),
            _ => string.Empty,
        };
    }

    public void Save()
    {
        Document.Save();
        RefreshAsset();
        RetainedPanes.SyncAll();
    }

    public void Update(float DeltaSeconds)
    {
        Viewport.Render(Context);
        RetainedPanes.UpdateAll(DeltaSeconds);
    }

    public JsonObject Describe()
    {
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["assetId"] = Asset.Id,
            ["editorRootId"] = Context.EditorRootId,
            ["viewport"] = Viewport.Describe(),
            ["dirty"] = IsDirty,
            ["readOnly"] = IsReadOnly,
            ["documentRevision"] = Document.Revision,
            ["savepointRevision"] = Document.SavepointRevision,
            ["shader"] = Material.Shader,
            ["baseColor"] = new JsonArray(Material.BaseColor.R,
                Material.BaseColor.G, Material.BaseColor.B, Material.BaseColor.A),
            ["metallic"] = Material.Metallic,
            ["roughness"] = Material.Roughness,
            ["albedoMap"] = Material.AlbedoMap,
            ["normalMap"] = Material.NormalMap,
            ["metallicRoughnessMap"] = Material.MetallicRoughnessMap,
            ["normalScale"] = Material.NormalScale,
            ["blendMode"] = Material.BlendMode.ToString(),
            ["emissiveColor"] = new JsonArray(Material.EmissiveColor.R,
                Material.EmissiveColor.G, Material.EmissiveColor.B),
            ["emissiveIntensity"] = Material.EmissiveIntensity,
        };
    }

    public void Dispose()
    {
        RetainedPanes.Dispose();
    }

    private void ApplyField(string Field, string Value)
    {
        var Trimmed = (Value ?? string.Empty).Trim();
        var Changed = Document.Edit("material-field", Root =>
        {
            SetField(Root, Field, Trimmed);
        }, out var Message);
        if (Changed)
        {
            RefreshAsset();
            RetainedPanes.SyncAll();
        }
        else
        {
            if (Message.Length != 0)
            {
                Context.SetStatus(Message);
            }
            RetainedPanes.SyncPane("details", Force: true);
        }
    }

    private void RefreshAsset()
    {
        var Root = Document.Snapshot;
        Material = AssetContent.ParseMaterial(Root.ToJsonString(), Asset.Id);
    }

    private string BuildDetailsSignature()
    {
        var TextureCount = Context.Runtime.Assets?.Assets.Count(Item =>
            Item.Exists && string.Equals(Item.Type, "Texture", StringComparison.OrdinalIgnoreCase)) ?? 0;
        return Document.Revision.ToString(CultureInfo.InvariantCulture) + "|" +
            (IsReadOnly ? "1" : "0") + "|" +
            TextureCount.ToString(CultureInfo.InvariantCulture);
    }

    private string BuildSourceSignature()
    {
        return Document.Revision.ToString(CultureInfo.InvariantCulture);
    }

    private static string BuildDiagnosticsSignature()
    {
        return "empty";
    }

    private void RebuildDetailsPane(UiHost Host)
    {
        var (Scroll, Content) = AssetEditorRetainedUi.CreateScrollRoot("materialDetailsScroll");
        var TextureOptions = UiEditorHostBridge.BuildAssetOptions(Context.Runtime.Assets, "Texture", "(None)");

        var (IdentityCard, IdentityBody) = AssetEditorRetainedUi.CreateSectionCard(
            "Material",
            IsReadOnly ? "Read-Only" : Material.BlendMode.ToString());
        IdentityBody.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Asset ID",
            Asset.Id,
            "material-asset-id"));
        IdentityBody.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Shader",
            Material.Shader,
            IsReadOnly,
            Value => ApplyField("shader", Value),
            "material-shader",
            ActionName: "editor.material-field:shader:"));
        IdentityBody.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
            "Blend Mode",
            "material-blend-mode",
            Material.BlendMode.ToString(),
            BlendModeOptions,
            IsReadOnly,
            Value => ApplyField("blendMode", Value),
            "editor.material-field:blendMode:"));
        Content.AddChild(IdentityCard);

        var (SurfaceCard, SurfaceBody) = AssetEditorRetainedUi.CreateSectionCard("Surface");
        var BaseColorSwatch = AssetEditorRetainedUi.CreateColorSwatch(
            ToUiColor(Material.BaseColor.R, Material.BaseColor.G, Material.BaseColor.B, Material.BaseColor.A));
        SurfaceBody.AddChild(AssetEditorRetainedUi.CreateVectorFieldRowWithHeaderRight(
            "Base Color",
            [
                ("R", "material-color-r", UiValueEditors.Format(Material.BaseColor.R), Value => ApplyField("color-r", Value), "editor.material-field:color-r:"),
                ("G", "material-color-g", UiValueEditors.Format(Material.BaseColor.G), Value => ApplyField("color-g", Value), "editor.material-field:color-g:"),
                ("B", "material-color-b", UiValueEditors.Format(Material.BaseColor.B), Value => ApplyField("color-b", Value), "editor.material-field:color-b:"),
                ("A", "material-color-a", UiValueEditors.Format(Material.BaseColor.A), Value => ApplyField("color-a", Value), "editor.material-field:color-a:"),
            ],
            IsReadOnly,
            BaseColorSwatch));
        SurfaceBody.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Metallic",
            Material.Metallic.ToString("0.###", CultureInfo.InvariantCulture),
            IsReadOnly,
            Value => ApplyField("metallic", Value),
            "material-metallic",
            "0..1",
            "editor.material-field:metallic:"));
        SurfaceBody.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Roughness",
            Material.Roughness.ToString("0.###", CultureInfo.InvariantCulture),
            IsReadOnly,
            Value => ApplyField("roughness", Value),
            "material-roughness",
            "0..1",
            "editor.material-field:roughness:"));
        SurfaceBody.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Normal Scale",
            Material.NormalScale.ToString("0.###", CultureInfo.InvariantCulture),
            IsReadOnly,
            Value => ApplyField("normalScale", Value),
            "material-normal-scale",
            "0..4",
            "editor.material-field:normalScale:"));
        Content.AddChild(SurfaceCard);

        var (EmissiveCard, EmissiveBody) = AssetEditorRetainedUi.CreateSectionCard("Emissive");
        var EmissiveSwatch = AssetEditorRetainedUi.CreateColorSwatch(
            ToUiColor(Material.EmissiveColor.R, Material.EmissiveColor.G, Material.EmissiveColor.B, 1.0f));
        EmissiveBody.AddChild(AssetEditorRetainedUi.CreateVectorFieldRowWithHeaderRight(
            "Emissive Color",
            [
                ("R", "material-emissive-r", UiValueEditors.Format(Material.EmissiveColor.R), Value => ApplyField("emissive-r", Value), "editor.material-field:emissive-r:"),
                ("G", "material-emissive-g", UiValueEditors.Format(Material.EmissiveColor.G), Value => ApplyField("emissive-g", Value), "editor.material-field:emissive-g:"),
                ("B", "material-emissive-b", UiValueEditors.Format(Material.EmissiveColor.B), Value => ApplyField("emissive-b", Value), "editor.material-field:emissive-b:"),
            ],
            IsReadOnly,
            EmissiveSwatch));
        EmissiveBody.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Intensity",
            Material.EmissiveIntensity.ToString("0.###", CultureInfo.InvariantCulture),
            IsReadOnly,
            Value => ApplyField("emissiveIntensity", Value),
            "material-emissive-intensity",
            "0..100",
            "editor.material-field:emissiveIntensity:"));
        Content.AddChild(EmissiveCard);

        var (TextureCard, TextureBody) = AssetEditorRetainedUi.CreateSectionCard("Texture Maps");
        TextureBody.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
            "Albedo Map",
            "material-albedo-map",
            Material.AlbedoMap ?? string.Empty,
            WithCurrentOption(TextureOptions, Material.AlbedoMap),
            IsReadOnly,
            Value => ApplyField("albedoMap", Value),
            "editor.material-field:albedoMap:"));
        TextureBody.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
            "Normal Map",
            "material-normal-map",
            Material.NormalMap ?? string.Empty,
            WithCurrentOption(TextureOptions, Material.NormalMap),
            IsReadOnly,
            Value => ApplyField("normalMap", Value),
            "editor.material-field:normalMap:"));
        TextureBody.AddChild(AssetEditorRetainedUi.CreateSelectFieldRow(
            "Metallic Map",
            "material-metallic-roughness-map",
            Material.MetallicRoughnessMap ?? string.Empty,
            WithCurrentOption(TextureOptions, Material.MetallicRoughnessMap),
            IsReadOnly,
            Value => ApplyField("metallicRoughnessMap", Value),
            "editor.material-field:metallicRoughnessMap:"));
        Content.AddChild(TextureCard);

        Host.Root = Scroll;
    }

    private void RebuildSourcePane(UiHost Host)
    {
        Host.Root = AssetEditorRetainedUi.BuildSourceViewRoot(Document.Source);
    }

    private static void RebuildDiagnosticsPane(UiHost Host)
    {
        Host.Root = AssetEditorRetainedUi.BuildDiagnosticsViewRoot(Array.Empty<AssetDocumentDiagnostic>());
    }

    private static UiColor ToUiColor(float Red, float Green, float Blue, float Alpha)
    {
        return new UiColor(
            (byte)Math.Clamp((int)MathF.Round(Red * 255.0f), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(Green * 255.0f), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(Blue * 255.0f), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(Alpha * 255.0f), 0, 255));
    }

    private static void Validate(JsonObject Root)
    {
        _ = AssetContent.ParseMaterial(Root.ToJsonString(), "<material-editor>");
    }

    private static void SetField(JsonObject Root, string Field, string Value)
    {
        if (Field == "shader")
        {
            Root["shader"] = Value;
            return;
        }
        if (Field == "blendMode")
        {
            if (string.Equals(Value, nameof(MaterialBlendMode.Opaque), StringComparison.OrdinalIgnoreCase))
            {
                Root["blendMode"] = nameof(MaterialBlendMode.Opaque);
                return;
            }
            if (string.Equals(Value, nameof(MaterialBlendMode.AlphaBlend), StringComparison.OrdinalIgnoreCase))
            {
                Root["blendMode"] = nameof(MaterialBlendMode.AlphaBlend);
                return;
            }
            if (string.Equals(Value, nameof(MaterialBlendMode.Additive), StringComparison.OrdinalIgnoreCase))
            {
                Root["blendMode"] = nameof(MaterialBlendMode.Additive);
                return;
            }
            throw new InvalidDataException($"Unsupported Material blendMode '{Value}'");
        }
        if (Field is "albedoMap" or "normalMap" or "metallicRoughnessMap")
        {
            if (Value.Length == 0)
            {
                Root[Field] = null;
            }
            else
            {
                Root[Field] = Value;
            }
            return;
        }

        var Number = float.Parse(Value, NumberStyles.Float,
            CultureInfo.InvariantCulture);
        if (Field is "metallic" or "roughness" or "normalScale" or "emissiveIntensity")
        {
            Root[Field] = Number;
            return;
        }
        if (Field is "emissive-r" or "emissive-g" or "emissive-b")
        {
            var EmissiveIndex = Field switch
            {
                "emissive-r" => 0,
                "emissive-g" => 1,
                _ => 2,
            };
            var EmissiveArray = Root["emissiveColor"] as JsonArray;
            if (EmissiveArray is null || EmissiveArray.Count < 3)
            {
                EmissiveArray = new JsonArray(0.0f, 0.0f, 0.0f);
                Root["emissiveColor"] = EmissiveArray;
            }
            EmissiveArray[EmissiveIndex] = Number;
            return;
        }

        var Index = Field switch
        {
            "color-r" => 0,
            "color-g" => 1,
            "color-b" => 2,
            "color-a" => 3,
            _ => throw new InvalidDataException($"Unknown Material field '{Field}'"),
        };
        Root["baseColor"]!.AsArray()[Index] = Number;
    }

    private static IReadOnlyList<(string Id, string Label)> WithCurrentOption(
        IReadOnlyList<(string Id, string Label)> Options,
        string? CurrentValue)
    {
        if (string.IsNullOrWhiteSpace(CurrentValue) ||
            Options.Any(Option => string.Equals(Option.Id, CurrentValue, StringComparison.OrdinalIgnoreCase)))
        {
            return Options;
        }
        var List = new List<(string Id, string Label)>(Options.Count + 1);
        List.AddRange(Options);
        List.Add((CurrentValue, CurrentValue + " (missing)"));
        return List;
    }
}
