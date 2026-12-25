using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Editor.Layout;
using SharpEngine.UI;

namespace SharpEngine.Editor;

internal sealed class MaterialAssetEditorInstance : IAssetEditorInstance
{
    private readonly EditorAssetOpenContext Context;
    private readonly JsonAssetAuthoringDocument Document;
    private readonly Viewport3D Viewport;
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
        var Changed = Document.Edit("material-field", Root =>
        {
            SetField(Root, Field, Value);
        }, out var Message);
        if (Changed)
        {
            RefreshAsset();
        }
        else if (Message.Length != 0)
        {
            Context.SetStatus(Message);
        }
        return true;
    }

    public string BuildPaneMarkup(string PaneId)
    {
        return PaneId switch
        {
            "preview" => Viewport.BuildMarkup(Material.Name + " · " + Material.Shader),
            "details" => BuildDetailsMarkup(),
            "source" => AssetEditorInstanceUtilities.Source(Document.Source),
            "diagnostics" => AssetEditorInstanceUtilities.Diagnostics([]),
            _ => string.Empty,
        };
    }

    public void Save()
    {
        Document.Save();
        RefreshAsset();
    }

    public void Update(float DeltaSeconds)
    {
        Viewport.Render(Context);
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
    }

    private void RefreshAsset()
    {
        var Root = Document.Snapshot;
        Material = AssetContent.ParseMaterial(Root.ToJsonString(), Asset.Id);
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

    private string BuildDetailsMarkup()
    {
        var TextureOptions = UiEditorHostBridge.BuildAssetOptions(Context.Runtime.Assets, "Texture", "(None)");
        var Markup = new StringBuilder("<div class=\"asset-inspector\">")
            .Append(AssetEditorInstanceUtilities.ReadOnlyField("Asset ID", Asset.Id))
            .Append(AssetEditorInstanceUtilities.Field("Shader", Material.Shader,
                "editor.material-field:shader:", IsReadOnly));
        Markup.Append(SharpEngine.UI.UiValueEditors.Vector("Base Color", new[]
        {
            new SharpEngine.UI.UiValueInput("material-color-r", SharpEngine.UI.UiValueEditors.Format(Material.BaseColor.R), "editor.material-field:color-r:", IsReadOnly),
            new SharpEngine.UI.UiValueInput("material-color-g", SharpEngine.UI.UiValueEditors.Format(Material.BaseColor.G), "editor.material-field:color-g:", IsReadOnly),
            new SharpEngine.UI.UiValueInput("material-color-b", SharpEngine.UI.UiValueEditors.Format(Material.BaseColor.B), "editor.material-field:color-b:", IsReadOnly),
            new SharpEngine.UI.UiValueInput("material-color-a", SharpEngine.UI.UiValueEditors.Format(Material.BaseColor.A), "editor.material-field:color-a:", IsReadOnly),
        }, "RGBA"));
        Markup.Append(SharpEngine.UI.UiValueEditors.Vector("Emissive Color", new[]
        {
            new SharpEngine.UI.UiValueInput("material-emissive-r", SharpEngine.UI.UiValueEditors.Format(Material.EmissiveColor.R), "editor.material-field:emissive-r:", IsReadOnly),
            new SharpEngine.UI.UiValueInput("material-emissive-g", SharpEngine.UI.UiValueEditors.Format(Material.EmissiveColor.G), "editor.material-field:emissive-g:", IsReadOnly),
            new SharpEngine.UI.UiValueInput("material-emissive-b", SharpEngine.UI.UiValueEditors.Format(Material.EmissiveColor.B), "editor.material-field:emissive-b:", IsReadOnly),
        }, "RGB"));
        var Components = new[]
        {
            ("Metallic", "metallic", Material.Metallic, "0..1"),
            ("Roughness", "roughness", Material.Roughness, "0..1"),
            ("Normal Scale", "normalScale", Material.NormalScale, "0..4"),
            ("Emissive Intensity", "emissiveIntensity", Material.EmissiveIntensity, "0..100"),
        };
        foreach (var Component in Components)
        {
            Markup.Append(AssetEditorInstanceUtilities.Field(Component.Item1,
                Component.Item3.ToString("0.###", CultureInfo.InvariantCulture),
                $"editor.material-field:{Component.Item2}:", IsReadOnly, Component.Item4));
        }
        var BlendModeOptions = new (string Id, string Label)[]
        {
            (nameof(MaterialBlendMode.Opaque), nameof(MaterialBlendMode.Opaque)),
            (nameof(MaterialBlendMode.AlphaBlend), nameof(MaterialBlendMode.AlphaBlend)),
            (nameof(MaterialBlendMode.Additive), nameof(MaterialBlendMode.Additive)),
        };
        Markup.Append(SharpEngine.UI.UiValueEditors.Choice(
            "Blend Mode",
            "material-blend-mode",
            Material.BlendMode.ToString(),
            BlendModeOptions,
            "editor.material-field:blendMode:",
            IsReadOnly));
        Markup.Append(SharpEngine.UI.UiValueEditors.Reference(
            "Albedo Map",
            "material-albedo-map",
            Material.AlbedoMap ?? string.Empty,
            WithCurrentOption(TextureOptions, Material.AlbedoMap),
            "editor.material-field:albedoMap:",
            IsReadOnly));
        Markup.Append(SharpEngine.UI.UiValueEditors.Reference(
            "Normal Map",
            "material-normal-map",
            Material.NormalMap ?? string.Empty,
            WithCurrentOption(TextureOptions, Material.NormalMap),
            "editor.material-field:normalMap:",
            IsReadOnly));
        Markup.Append(SharpEngine.UI.UiValueEditors.Reference(
            "Metallic Roughness Map",
            "material-metallic-roughness-map",
            Material.MetallicRoughnessMap ?? string.Empty,
            WithCurrentOption(TextureOptions, Material.MetallicRoughnessMap),
            "editor.material-field:metallicRoughnessMap:",
            IsReadOnly));
        Markup.Append("</div>");
        return Markup.ToString();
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
