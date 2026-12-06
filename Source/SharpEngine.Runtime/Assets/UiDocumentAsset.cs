using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.UI;

namespace SharpEngine.Assets;

public enum UiBindingMode : byte
{
    OneWay = 0,
    TwoWay = 1,
}

public sealed record UiPropertyBindingData(string Path, UiBindingMode Mode = UiBindingMode.OneWay);

public sealed record UiCommandBindingData(string Name, string? Parameter = null);

public sealed record UiParameterDefinition(string Name, string Type, JsonNode? DefaultValue = null);

public sealed record UiBehaviorAttachmentData(
    string TypeId,
    IReadOnlyDictionary<string, string>? Properties = null);

public sealed record UiAnimationKeyframeData(
    float Time,
    float? Value = null,
    string? Color = null,
    string Easing = "SmoothStep");

public sealed record UiAnimationTrackData(
    string TargetId,
    string Property,
    IReadOnlyList<UiAnimationKeyframeData> Keyframes);

public sealed record UiAnimationClipData(
    string Name,
    float Duration = 0.35f,
    bool Loop = false,
    bool AutoPlay = false,
    IReadOnlyList<UiAnimationTrackData>? Tracks = null);

public sealed record UiWidgetSlotData
{
    public string WidthMode
    {
        get;
        init;
    } = "Auto";
    public float Width
    {
        get;
        init;
    }
    public string HeightMode
    {
        get;
        init;
    } = "Auto";
    public float Height
    {
        get;
        init;
    }
    public UiAlignment HorizontalAlignment
    {
        get;
        init;
    } = UiAlignment.Stretch;
    public UiAlignment VerticalAlignment
    {
        get;
        init;
    } = UiAlignment.Stretch;
    public UiThickness Margin
    {
        get;
        init;
    } = UiThickness.Zero;
    public float AnchorX
    {
        get;
        init;
    }
    public float AnchorY
    {
        get;
        init;
    }
    public float OffsetX
    {
        get;
        init;
    }
    public float OffsetY
    {
        get;
        init;
    }
    public bool ClipContent
    {
        get;
        init;
    }
    public int ZOrder
    {
        get;
        init;
    }

    public static UiWidgetSlotData Default
    {
        get;
    } = new();

    public UiLayoutSlot ToRuntimeSlot()
    {
        return new UiLayoutSlot
        {
            Width = ParseAxis(WidthMode, Width),
            Height = ParseAxis(HeightMode, Height),
            HorizontalAlignment = HorizontalAlignment,
            VerticalAlignment = VerticalAlignment,
            Margin = Margin,
            AnchorX = AnchorX,
            AnchorY = AnchorY,
            OffsetX = OffsetX,
            OffsetY = OffsetY,
            ClipContent = ClipContent,
            ZOrder = ZOrder,
        };
    }

    private static UiAxisSize ParseAxis(string Mode, float Value)
    {
        return Mode switch
        {
            "Fixed" => UiAxisSize.Fixed(MathF.Max(0.0f, Value)),
            "Fill" => UiAxisSize.Fill(Value > 0.0f ? Value : 1.0f),
            "Percent" => UiAxisSize.Percent(Math.Clamp(Value, 0.0f, 1.0f)),
            _ => UiAxisSize.Auto,
        };
    }
}

public sealed record UiWidgetLocalStyleData
{
    public string? BackgroundColor
    {
        get;
        init;
    }
    public string? TextColor
    {
        get;
        init;
    }
    public string? BorderColor
    {
        get;
        init;
    }
    public float? BorderThickness
    {
        get;
        init;
    }
    public string? CornerRadius
    {
        get;
        init;
    }
    public string? FontSize
    {
        get;
        init;
    }
    public UiFontRole? FontRole
    {
        get;
        init;
    }
    public UiTextAlignment? TextAlignment
    {
        get;
        init;
    }
    public UiVerticalAlignment? VerticalAlignment
    {
        get;
        init;
    }
    public UiTextOverflow? TextOverflow
    {
        get;
        init;
    }
    public UiThickness? Padding
    {
        get;
        init;
    }
    public float? Opacity
    {
        get;
        init;
    }
    public string? AccentColor
    {
        get;
        init;
    }

    public UiLocalStyleOverrides ToOverrides(UiThemeTokens Tokens)
    {
        return new UiLocalStyleOverrides
        {
            BackgroundColor = string.IsNullOrWhiteSpace(BackgroundColor) ? null : Tokens.ResolveColor(BackgroundColor, UiColor.Transparent),
            TextColor = string.IsNullOrWhiteSpace(TextColor) ? null : Tokens.ResolveColor(TextColor, Tokens.Colors["text.primary"]),
            BorderColor = string.IsNullOrWhiteSpace(BorderColor) ? null : Tokens.ResolveColor(BorderColor, UiColor.Transparent),
            BorderThickness = BorderThickness,
            CornerRadius = string.IsNullOrWhiteSpace(CornerRadius) ? null : Tokens.ResolveRadius(CornerRadius, 0.0f),
            FontSize = string.IsNullOrWhiteSpace(FontSize) ? null : Tokens.ResolveFontSize(FontSize, 14.0f),
            FontRole = FontRole,
            TextAlignment = TextAlignment,
            VerticalAlignment = VerticalAlignment,
            TextOverflow = TextOverflow,
            Padding = Padding,
            Opacity = Opacity,
            AccentColor = string.IsNullOrWhiteSpace(AccentColor) ? null : Tokens.ResolveColor(AccentColor, Tokens.Colors["accent.primary"]),
        };
    }
}

public sealed record UiWidgetPropsData
{
    public string? Text
    {
        get;
        init;
    }
    public string? Placeholder
    {
        get;
        init;
    }
    public string? ImageAsset
    {
        get;
        init;
    }
    public UiThickness? NineSliceMargins
    {
        get;
        init;
    }
    public bool? PreserveAspect
    {
        get;
        init;
    }
    public float? Gap
    {
        get;
        init;
    }
    public int? Columns
    {
        get;
        init;
    }
    public float? ItemHeight
    {
        get;
        init;
    }
    public UiThickness? Padding
    {
        get;
        init;
    }
    public bool? AllowVertical
    {
        get;
        init;
    }
    public bool? AllowHorizontal
    {
        get;
        init;
    }
    public string? Orientation
    {
        get;
        init;
    }
    public float? SplitRatio
    {
        get;
        init;
    }
    public float? MinFirstSize
    {
        get;
        init;
    }
    public float? MinSecondSize
    {
        get;
        init;
    }
    public double? Min
    {
        get;
        init;
    }
    public double? Max
    {
        get;
        init;
    }
    public double? Step
    {
        get;
        init;
    }
    public double? Value
    {
        get;
        init;
    }
    public bool? Checked
    {
        get;
        init;
    }
    public bool? ShowValueText
    {
        get;
        init;
    }
    public bool? ShowPercentage
    {
        get;
        init;
    }
    public bool? AllowAlpha
    {
        get;
        init;
    }
    public IReadOnlyList<UiSelectOption>? Options
    {
        get;
        init;
    }
    public string? ComponentAsset
    {
        get;
        init;
    }
    public string? SlotName
    {
        get;
        init;
    }
    public string? CustomWidgetType
    {
        get;
        init;
    }
    public string? ConditionPath
    {
        get;
        init;
    }
    public string? ItemsPath
    {
        get;
        init;
    }
    public IReadOnlyDictionary<string, string>? ParameterOverrides
    {
        get;
        init;
    }
}

public sealed record UiWidgetNode
{
    public string Id
    {
        get;
        init;
    } = string.Empty;
    public string Type
    {
        get;
        init;
    } = "Panel";
    public string Name
    {
        get;
        init;
    } = string.Empty;
    public string? StyleId
    {
        get;
        init;
    }
    public bool Visible
    {
        get;
        init;
    } = true;
    public bool Enabled
    {
        get;
        init;
    } = true;
    public string? Tooltip
    {
        get;
        init;
    }
    public UiWidgetSlotData Slot
    {
        get;
        init;
    } = UiWidgetSlotData.Default;
    public UiWidgetPropsData Props
    {
        get;
        init;
    } = new();
    public UiWidgetLocalStyleData? LocalStyle
    {
        get;
        init;
    }
    public IReadOnlyDictionary<string, UiPropertyBindingData>? Bindings
    {
        get;
        init;
    }
    public UiCommandBindingData? Command
    {
        get;
        init;
    }
    public IReadOnlyList<UiBehaviorAttachmentData> Behaviors
    {
        get;
        init;
    } = Array.Empty<UiBehaviorAttachmentData>();
    public IReadOnlyList<UiWidgetNode> Children
    {
        get;
        init;
    } = Array.Empty<UiWidgetNode>();
}

/// <summary>
/// Canonical source format for runtime & component UI screens in schema v2:
/// a strictly validated structured widget tree backed by .suitheme tokens and .suistyle presets.
/// Raw HTML/RML/CSS strings and CSS selectors are disallowed by design.
/// </summary>
public sealed class UiDocumentAsset
{
    public const int CurrentSchemaVersion = 2;
    public const string AssetType = "UiDocument";
    public const string Importer = "SharpEngine.UiDocumentJson";
    public const string FileSuffix = ".sui";

    public static readonly IReadOnlySet<string> AllowedNodeTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "Canvas", "HorizontalStack", "VerticalStack", "WrapStack", "UniformGrid", "Overlay", "ScrollView", "SplitPanel",
        "Panel", "Text", "Image", "Button", "TextInput", "NumberInput",
        "CheckBox", "Select", "Slider", "ProgressBar", "ColorPicker", "TreeView", "ListView",
        "WidgetUse", "Slot", "If", "Repeat", "CustomWidget",
    };

    private static readonly HashSet<string> AllowedRootFields = new(StringComparer.Ordinal)
    {
        "$schema", "schemaVersion", "name", "referenceSize", "theme", "styles",
        "viewModelContract", "controller", "parameters", "designSamples", "animations", "root",
    };

    private static readonly HashSet<string> AllowedNodeFields = new(StringComparer.Ordinal)
    {
        "id", "type", "name", "styleId", "visible", "enabled", "tooltip",
        "slot", "props", "localStyle", "bindings", "command", "behaviors", "children",
    };

    private static readonly HashSet<string> AllowedBehaviorFields = new(StringComparer.Ordinal)
    {
        "type", "props",
    };

    private static readonly HashSet<string> AllowedLocalStyleFields = new(StringComparer.Ordinal)
    {
        "backgroundColor", "textColor", "borderColor", "borderThickness",
        "cornerRadius", "fontSize", "fontRole", "textAlignment", "verticalAlignment",
        "textOverflow", "padding", "opacity", "accentColor",
    };

    private UiDocumentAsset(
        string Name,
        UiSize ReferenceSize,
        string? Theme,
        IReadOnlyList<string> Styles,
        string? ViewModelContract,
        IReadOnlyList<UiParameterDefinition> Parameters,
        IReadOnlyDictionary<string, JsonObject> DesignSamples,
        UiWidgetNode Root,
        string? Controller = null,
        IReadOnlyList<UiAnimationClipData>? Animations = null)
    {
        this.Name = Name;
        this.ReferenceSize = ReferenceSize;
        this.Theme = Theme;
        this.Styles = Styles;
        this.ViewModelContract = ViewModelContract;
        this.Parameters = Parameters;
        this.DesignSamples = DesignSamples;
        this.Root = Root;
        this.Controller = Controller;
        this.Animations = Animations ?? Array.Empty<UiAnimationClipData>();
    }

    public string Name
    {
        get;
    }
    public UiSize ReferenceSize
    {
        get;
    }
    public string? Theme
    {
        get;
    }
    public IReadOnlyList<string> Styles
    {
        get;
    }
    public string? ViewModelContract
    {
        get;
    }
    public string? Controller
    {
        get;
    }
    public IReadOnlyList<UiParameterDefinition> Parameters
    {
        get;
    }
    public IReadOnlyDictionary<string, JsonObject> DesignSamples
    {
        get;
    }
    public IReadOnlyList<UiAnimationClipData> Animations
    {
        get;
    }
    public UiWidgetNode Root
    {
        get;
    }

    public static UiDocumentAsset Create(
        string Name,
        UiWidgetNode Root,
        UiSize? ReferenceSize = null,
        string? Theme = "engine://ui/default-theme",
        IReadOnlyList<string>? Styles = null,
        string? ViewModelContract = null,
        IReadOnlyList<UiParameterDefinition>? Parameters = null,
        IReadOnlyDictionary<string, JsonObject>? DesignSamples = null,
        string? Controller = null,
        IReadOnlyList<UiAnimationClipData>? Animations = null)
    {
        var Asset = new UiDocumentAsset(
            string.IsNullOrWhiteSpace(Name) ? "Untitled Screen" : Name.Trim(),
            ReferenceSize ?? new UiSize(1280.0f, 720.0f),
            string.IsNullOrWhiteSpace(Theme) ? null : Theme.Trim(),
            Styles ?? ["engine://ui/default-styles"],
            string.IsNullOrWhiteSpace(ViewModelContract) ? null : ViewModelContract.Trim(),
            Parameters ?? Array.Empty<UiParameterDefinition>(),
            DesignSamples ?? new Dictionary<string, JsonObject>(StringComparer.Ordinal),
            Root,
            string.IsNullOrWhiteSpace(Controller) ? null : Controller.Trim(),
            Animations ?? Array.Empty<UiAnimationClipData>());
        return Parse(Asset.Serialize());
    }

    public UiDocumentAsset WithoutDesignSamples()
    {
        return new UiDocumentAsset(
            Name,
            ReferenceSize,
            Theme,
            Styles,
            ViewModelContract,
            Parameters,
            new Dictionary<string, JsonObject>(StringComparer.Ordinal),
            Root,
            Controller,
            Animations);
    }

    public UiDocumentAsset WithRoot(UiWidgetNode NextRoot)
    {
        return Parse(new UiDocumentAsset(
            Name,
            ReferenceSize,
            Theme,
            Styles,
            ViewModelContract,
            Parameters,
            DesignSamples,
            NextRoot,
            Controller,
            Animations).Serialize());
    }

    public JsonObject ToJson()
    {
        var Result = new JsonObject
        {
            ["$schema"] = "https://sharpengine.dev/schemas/ui-document-v2.json",
            ["schemaVersion"] = CurrentSchemaVersion,
            ["name"] = Name,
            ["referenceSize"] = new JsonObject
            {
                ["width"] = ReferenceSize.Width,
                ["height"] = ReferenceSize.Height,
            },
        };
        if (!string.IsNullOrWhiteSpace(Theme))
        {
            Result["theme"] = Theme;
        }
        if (Styles.Count > 0)
        {
            Result["styles"] = new JsonArray(Styles.Select(S => (JsonNode)JsonValue.Create(S)!).ToArray());
        }
        if (!string.IsNullOrWhiteSpace(ViewModelContract))
        {
            Result["viewModelContract"] = ViewModelContract;
        }
        if (!string.IsNullOrWhiteSpace(Controller))
        {
            Result["controller"] = Controller;
        }
        if (Parameters.Count > 0)
        {
            var ParamArray = new JsonArray();
            foreach (var Param in Parameters)
            {
                var ParamObj = new JsonObject
                {
                    ["name"] = Param.Name,
                    ["type"] = Param.Type,
                };
                if (Param.DefaultValue is not null)
                {
                    ParamObj["defaultValue"] = Param.DefaultValue.DeepClone();
                }
                ParamArray.Add(ParamObj);
            }
            Result["parameters"] = ParamArray;
        }
        if (DesignSamples.Count > 0)
        {
            var SamplesObj = new JsonObject();
            foreach (var Pair in DesignSamples.OrderBy(P => P.Key, StringComparer.Ordinal))
            {
                SamplesObj[Pair.Key] = Pair.Value.DeepClone();
            }
            Result["designSamples"] = SamplesObj;
        }
        if (Animations.Count > 0)
        {
            Result["animations"] = SerializeAnimations(Animations);
        }
        Result["root"] = SerializeNode(Root);
        return Result;
    }

    public string Serialize(bool Indented = true)
    {
        return ToJson().ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = Indented,
        });
    }

    public static UiDocumentAsset Parse(string Json, string Source = "<memory>")
    {
        JsonNode? Parsed;
        try
        {
            Parsed = JsonNode.Parse(Json);
        }
        catch (JsonException Exception)
        {
            throw Error("SEUI_JSON_INVALID", Source, Exception.Message);
        }
        var Root = Parsed as JsonObject;
        if (Root is null)
        {
            throw Error("SEUI_ROOT_INVALID", Source, "UI document root must be a JSON object");
        }
        foreach (var Key in Root.Select(P => P.Key))
        {
            if (!AllowedRootFields.Contains(Key))
            {
                throw Error("SEUI_FIELD_UNKNOWN", Source, $"Unknown UI document field '{Key}'");
            }
        }
        var VerVal = Root["schemaVersion"] as JsonValue;
        int Version = 0;
        var HasVersion = VerVal is not null && VerVal.TryGetValue(out Version);
        if (!HasVersion)
        {
            throw Error("SEUI_FIELD_INVALID", Source, "'schemaVersion' requires an integer");
        }
        if (Version != CurrentSchemaVersion)
        {
            throw Error("SEUI_SCHEMA_UNSUPPORTED", Source,
                $"UI document schemaVersion must be {CurrentSchemaVersion}, got {Version}");
        }

        var Name = (Root["name"] as JsonValue)?.GetValue<string?>()?.Trim();
        if (string.IsNullOrWhiteSpace(Name))
        {
            throw Error("SEUI_FIELD_INVALID", Source, "'name' is required");
        }

        var RefSize = new UiSize(1280.0f, 720.0f);
        var RefObj = Root["referenceSize"] as JsonObject;
        if (RefObj is not null)
        {
            var W = (RefObj["width"] as JsonValue)?.GetValue<double?>() ?? 1280.0;
            var H = (RefObj["height"] as JsonValue)?.GetValue<double?>() ?? 720.0;
            if (!double.IsFinite(W) || !double.IsFinite(H) || W <= 0.0 || H <= 0.0)
            {
                throw Error("SEUI_FIELD_INVALID", Source, "'referenceSize' width and height must be positive");
            }
            RefSize = new UiSize((float)W, (float)H);
        }

        var Theme = (Root["theme"] as JsonValue)?.GetValue<string?>()?.Trim();
        var Styles = new List<string>();
        var StyleArr = Root["styles"] as JsonArray;
        if (StyleArr is not null)
        {
            foreach (var Item in StyleArr)
            {
                var StyleUri = (Item as JsonValue)?.GetValue<string?>()?.Trim();
                if (string.IsNullOrWhiteSpace(StyleUri) ||
                    !(StyleUri.StartsWith("engine://", StringComparison.Ordinal) ||
                      StyleUri.StartsWith("project://", StringComparison.Ordinal)))
                {
                    throw Error("SEUI_FIELD_INVALID", Source, "Each entry in 'styles' must be an engine:// or project:// asset URI");
                }
                Styles.Add(StyleUri);
            }
        }

        var Contract = (Root["viewModelContract"] as JsonValue)?.GetValue<string?>()?.Trim();
        string? Controller = null;
        var ControllerNode = Root["controller"];
        if (ControllerNode is not null)
        {
            var ControllerVal = ControllerNode as JsonValue;
            string? RawController = null;
            var HasControllerStr = ControllerVal is not null && ControllerVal.TryGetValue<string>(out RawController);
            if (!HasControllerStr)
            {
                throw Error("SEUI_FIELD_INVALID", Source, "'controller' must be a string");
            }
            if (!string.IsNullOrWhiteSpace(RawController))
            {
                Controller = RawController.Trim();
            }
        }
        var Parameters = ParseParameters(Root["parameters"], Source);
        var Samples = ParseSamples(Root["designSamples"], Source);
        var Animations = ParseAnimations(Root["animations"], Source);

        var RootNodeObj = Root["root"] as JsonObject;
        if (RootNodeObj is null)
        {
            throw Error("SEUI_FIELD_INVALID", Source, "'root' widget node is required");
        }

        var SeenIds = new HashSet<string>(StringComparer.Ordinal);
        var RootNode = ParseNode(RootNodeObj, Source, SeenIds);

        return new UiDocumentAsset(
            Name,
            RefSize,
            string.IsNullOrWhiteSpace(Theme) ? null : Theme,
            Styles,
            string.IsNullOrWhiteSpace(Contract) ? null : Contract,
            Parameters,
            Samples,
            RootNode,
            Controller,
            Animations);
    }

    public static UiDocumentAsset Load(string Path)
    {
        var Full = System.IO.Path.GetFullPath(Path);
        return Parse(File.ReadAllText(Full), Full);
    }

    public IEnumerable<UiWidgetNode> DescendantsAndSelf()
    {
        var Stack = new Stack<UiWidgetNode>();
        Stack.Push(Root);
        while (Stack.Count > 0)
        {
            var Node = Stack.Pop();
            yield return Node;
            for (var I = Node.Children.Count - 1; I >= 0; I--)
            {
                Stack.Push(Node.Children[I]);
            }
        }
    }

    private static IReadOnlyList<UiParameterDefinition> ParseParameters(JsonNode? Node, string Source)
    {
        var List = new List<UiParameterDefinition>();
        if (Node is null)
        {
            return List;
        }
        var Arr = Node as JsonArray;
        if (Arr is null)
        {
            throw Error("SEUI_FIELD_INVALID", Source, "'parameters' must be an array");
        }
        foreach (var Item in Arr)
        {
            var Obj = Item as JsonObject;
            if (Obj is null)
            {
                throw Error("SEUI_FIELD_INVALID", Source, "Parameter definition must be an object");
            }
            var ParamName = (Obj["name"] as JsonValue)?.GetValue<string?>()?.Trim();
            var ParamType = (Obj["type"] as JsonValue)?.GetValue<string?>()?.Trim() ?? "string";
            if (string.IsNullOrWhiteSpace(ParamName))
            {
                throw Error("SEUI_FIELD_INVALID", Source, "Parameter requires a 'name'");
            }
            List.Add(new UiParameterDefinition(ParamName, ParamType, Obj["defaultValue"]?.DeepClone()));
        }
        return List;
    }

    private static IReadOnlyDictionary<string, JsonObject> ParseSamples(JsonNode? Node, string Source)
    {
        var Map = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        if (Node is null)
        {
            return Map;
        }
        var Obj = Node as JsonObject;
        if (Obj is null)
        {
            throw Error("SEUI_FIELD_INVALID", Source, "'designSamples' must be an object");
        }
        foreach (var Pair in Obj)
        {
            var SampleObj = Pair.Value as JsonObject;
            if (SampleObj is null)
            {
                throw Error("SEUI_FIELD_INVALID", Source, $"Design sample '{Pair.Key}' must be a JSON object");
            }
            Map[Pair.Key] = (JsonObject)SampleObj.DeepClone();
        }
        return Map;
    }

    private static UiWidgetNode ParseNode(JsonObject Obj, string Source, HashSet<string> SeenIds)
    {
        foreach (var Key in Obj.Select(P => P.Key))
        {
            if (!AllowedNodeFields.Contains(Key))
            {
                throw Error("SEUI_FIELD_UNKNOWN", Source, $"Unknown widget node field '{Key}'");
            }
        }
        var Type = (Obj["type"] as JsonValue)?.GetValue<string?>()?.Trim() ?? string.Empty;
        if (!AllowedNodeTypes.Contains(Type))
        {
            throw Error("SEUI_NODE_TYPE_INVALID", Source, $"Unsupported UI widget node type '{Type}'");
        }
        var Id = (Obj["id"] as JsonValue)?.GetValue<string?>()?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(Id) && !SeenIds.Add(Id))
        {
            throw Error("SEUI_DUPLICATE_ID", Source, $"Duplicate UI node id '{Id}'");
        }
        var Name = (Obj["name"] as JsonValue)?.GetValue<string?>()?.Trim() ?? string.Empty;
        var StyleId = (Obj["styleId"] as JsonValue)?.GetValue<string?>()?.Trim();
        var Visible = (Obj["visible"] as JsonValue)?.GetValue<bool?>() ?? true;
        var Enabled = (Obj["enabled"] as JsonValue)?.GetValue<bool?>() ?? true;
        var Tooltip = (Obj["tooltip"] as JsonValue)?.GetValue<string?>();

        var Slot = ParseSlot(Obj["slot"] as JsonObject);
        var Props = ParseProps(Obj["props"] as JsonObject, Source);
        var LocalStyle = ParseLocalStyle(Obj["localStyle"] as JsonObject, Source);
        var Bindings = ParseBindings(Obj["bindings"] as JsonObject, Source);
        var Command = ParseCommand(Obj["command"] as JsonObject);
        var Behaviors = ParseBehaviors(Obj["behaviors"], Source, Id);

        var Children = new List<UiWidgetNode>();
        var ChildrenArr = Obj["children"] as JsonArray;
        if (ChildrenArr is not null)
        {
            foreach (var ChildNode in ChildrenArr)
            {
                var ChildObj = ChildNode as JsonObject;
                if (ChildObj is null)
                {
                    throw Error("SEUI_FIELD_INVALID", Source, "Every child in 'children' must be an object");
                }
                Children.Add(ParseNode(ChildObj, Source, SeenIds));
            }
        }

        return new UiWidgetNode
        {
            Id = Id,
            Type = Type,
            Name = Name,
            StyleId = string.IsNullOrWhiteSpace(StyleId) ? null : StyleId,
            Visible = Visible,
            Enabled = Enabled,
            Tooltip = Tooltip,
            Slot = Slot,
            Props = Props,
            LocalStyle = LocalStyle,
            Bindings = Bindings,
            Command = Command,
            Behaviors = Behaviors,
            Children = Children,
        };
    }

    private static IReadOnlyList<UiBehaviorAttachmentData> ParseBehaviors(
        JsonNode? Node,
        string Source,
        string NodeId)
    {
        if (Node is null)
        {
            return Array.Empty<UiBehaviorAttachmentData>();
        }
        var Arr = Node as JsonArray;
        if (Arr is null)
        {
            throw Error("SEUI_BEHAVIOR_INVALID", Source, $"Node '{NodeId}' field 'behaviors' must be an array");
        }
        var Result = new List<UiBehaviorAttachmentData>(Arr.Count);
        var SeenTypes = new HashSet<string>(StringComparer.Ordinal);
        for (var Index = 0; Index < Arr.Count; Index++)
        {
            var ItemObj = Arr[Index] as JsonObject;
            if (ItemObj is null)
            {
                throw Error("SEUI_BEHAVIOR_INVALID", Source, $"Node '{NodeId}' behavior entry at index {Index} must be an object");
            }
            foreach (var Key in ItemObj.Select(Pair => Pair.Key))
            {
                if (!AllowedBehaviorFields.Contains(Key))
                {
                    throw Error("SEUI_BEHAVIOR_INVALID", Source, $"Unknown behavior field '{Key}' on node '{NodeId}'");
                }
            }
            var TypeVal = ItemObj["type"] as JsonValue;
            string? RawType = null;
            var HasType = TypeVal is not null && TypeVal.TryGetValue<string>(out RawType);
            if (!HasType || string.IsNullOrWhiteSpace(RawType))
            {
                throw Error("SEUI_BEHAVIOR_INVALID", Source, $"Node '{NodeId}' behavior at index {Index} requires a non-empty 'type'");
            }
            var TypeId = RawType.Trim();
            if (!SeenTypes.Add(TypeId))
            {
                throw Error("SEUI_BEHAVIOR_INVALID", Source, $"Duplicate behavior '{TypeId}' on node '{NodeId}'");
            }
            Dictionary<string, string>? PropsMap = null;
            var PropsNode = ItemObj["props"];
            if (PropsNode is not null)
            {
                var PropsObj = PropsNode as JsonObject;
                if (PropsObj is null)
                {
                    throw Error("SEUI_BEHAVIOR_INVALID", Source, $"Behavior '{TypeId}' on node '{NodeId}' field 'props' must be an object");
                }
                PropsMap = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var Pair in PropsObj)
                {
                    PropsMap[Pair.Key] = ExtractScalarString(Pair.Value);
                }
            }
            Result.Add(new UiBehaviorAttachmentData(TypeId, PropsMap));
        }
        return Result;
    }

    private static string ExtractScalarString(JsonNode? Node)
    {
        var Val = Node as JsonValue;
        if (Val is null)
        {
            return string.Empty;
        }
        string? Str = null;
        if (Val.TryGetValue<string>(out Str) && Str is not null)
        {
            return Str;
        }
        bool BoolVal = false;
        if (Val.TryGetValue<bool>(out BoolVal))
        {
            return BoolVal ? "true" : "false";
        }
        return Val.ToJsonString().Trim('"');
    }

    private static UiWidgetSlotData ParseSlot(JsonObject? Obj)
    {
        if (Obj is null)
        {
            return UiWidgetSlotData.Default;
        }
        var HAlign = Enum.TryParse<UiAlignment>((Obj["horizontalAlignment"] as JsonValue)?.GetValue<string?>(), true, out var ParsedH)
            ? ParsedH : UiAlignment.Stretch;
        var VAlign = Enum.TryParse<UiAlignment>((Obj["verticalAlignment"] as JsonValue)?.GetValue<string?>(), true, out var ParsedV)
            ? ParsedV : UiAlignment.Stretch;
        return new UiWidgetSlotData
        {
            WidthMode = (Obj["widthMode"] as JsonValue)?.GetValue<string?>() ?? "Auto",
            Width = (Obj["width"] as JsonValue)?.GetValue<float?>() ?? 0.0f,
            HeightMode = (Obj["heightMode"] as JsonValue)?.GetValue<string?>() ?? "Auto",
            Height = (Obj["height"] as JsonValue)?.GetValue<float?>() ?? 0.0f,
            HorizontalAlignment = HAlign,
            VerticalAlignment = VAlign,
            Margin = ParseThicknessOrZero(Obj["margin"]),
            AnchorX = (Obj["anchorX"] as JsonValue)?.GetValue<float?>() ?? 0.0f,
            AnchorY = (Obj["anchorY"] as JsonValue)?.GetValue<float?>() ?? 0.0f,
            OffsetX = (Obj["offsetX"] as JsonValue)?.GetValue<float?>() ?? 0.0f,
            OffsetY = (Obj["offsetY"] as JsonValue)?.GetValue<float?>() ?? 0.0f,
            ClipContent = (Obj["clipContent"] as JsonValue)?.GetValue<bool?>() ?? false,
            ZOrder = (Obj["zOrder"] as JsonValue)?.GetValue<int?>() ?? 0,
        };
    }

    private static UiWidgetPropsData ParseProps(JsonObject? Obj, string Source)
    {
        if (Obj is null)
        {
            return new UiWidgetPropsData();
        }
        List<UiSelectOption>? Options = null;
        var OptArr = Obj["options"] as JsonArray;
        if (OptArr is not null)
        {
            Options = new List<UiSelectOption>();
            foreach (var Item in OptArr)
            {
                var OptObj = Item as JsonObject;
                if (OptObj is not null)
                {
                    var Val = (OptObj["value"] as JsonValue)?.GetValue<string?>() ?? string.Empty;
                    var Label = (OptObj["label"] as JsonValue)?.GetValue<string?>() ?? Val;
                    Options.Add(new UiSelectOption(Val, Label));
                }
            }
        }
        Dictionary<string, string>? ParamOverrides = null;
        var OvObj = Obj["parameterOverrides"] as JsonObject;
        if (OvObj is not null)
        {
            ParamOverrides = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var Pair in OvObj)
            {
                ParamOverrides[Pair.Key] = (Pair.Value as JsonValue)?.ToJsonString().Trim('"') ?? string.Empty;
            }
        }
        var Min = (Obj["min"] as JsonValue)?.GetValue<double?>();
        var Max = (Obj["max"] as JsonValue)?.GetValue<double?>();
        var Step = (Obj["step"] as JsonValue)?.GetValue<double?>();
        if (Min.HasValue && Max.HasValue && Min.Value > Max.Value)
        {
            throw Error("UI_CONTROL_VALUE_INVALID", Source, $"Numeric control 'min' ({Min.Value}) cannot exceed 'max' ({Max.Value})");
        }
        if (Step.HasValue && (!double.IsFinite(Step.Value) || Step.Value <= 0.0))
        {
            throw Error("UI_CONTROL_VALUE_INVALID", Source, $"Numeric control 'step' ({Step.Value}) must be finite and positive");
        }

        return new UiWidgetPropsData
        {
            Text = (Obj["text"] as JsonValue)?.GetValue<string?>(),
            Placeholder = (Obj["placeholder"] as JsonValue)?.GetValue<string?>(),
            ImageAsset = (Obj["imageAsset"] as JsonValue)?.GetValue<string?>(),
            NineSliceMargins = Obj["nineSliceMargins"] is null ? null : UiStyleAsset.ParseThickness(Obj["nineSliceMargins"], Source),
            PreserveAspect = (Obj["preserveAspect"] as JsonValue)?.GetValue<bool?>(),
            Gap = (Obj["gap"] as JsonValue)?.GetValue<float?>(),
            Columns = (Obj["columns"] as JsonValue)?.GetValue<int?>(),
            ItemHeight = (Obj["itemHeight"] as JsonValue)?.GetValue<float?>(),
            Padding = Obj["padding"] is null ? null : UiStyleAsset.ParseThickness(Obj["padding"], Source),
            AllowVertical = (Obj["allowVertical"] as JsonValue)?.GetValue<bool?>(),
            AllowHorizontal = (Obj["allowHorizontal"] as JsonValue)?.GetValue<bool?>(),
            Orientation = (Obj["orientation"] as JsonValue)?.GetValue<string?>(),
            SplitRatio = (Obj["splitRatio"] as JsonValue)?.GetValue<float?>(),
            MinFirstSize = (Obj["minFirstSize"] as JsonValue)?.GetValue<float?>(),
            MinSecondSize = (Obj["minSecondSize"] as JsonValue)?.GetValue<float?>(),
            Min = Min,
            Max = Max,
            Step = Step,
            Value = (Obj["value"] as JsonValue)?.GetValue<double?>(),
            Checked = (Obj["checked"] as JsonValue)?.GetValue<bool?>(),
            ShowValueText = (Obj["showValueText"] as JsonValue)?.GetValue<bool?>(),
            ShowPercentage = (Obj["showPercentage"] as JsonValue)?.GetValue<bool?>(),
            AllowAlpha = (Obj["allowAlpha"] as JsonValue)?.GetValue<bool?>(),
            Options = Options,
            ComponentAsset = (Obj["componentAsset"] as JsonValue)?.GetValue<string?>(),
            SlotName = (Obj["slotName"] as JsonValue)?.GetValue<string?>(),
            CustomWidgetType = (Obj["customWidgetType"] as JsonValue)?.GetValue<string?>(),
            ConditionPath = (Obj["conditionPath"] as JsonValue)?.GetValue<string?>(),
            ItemsPath = (Obj["itemsPath"] as JsonValue)?.GetValue<string?>(),
            ParameterOverrides = ParamOverrides,
        };
    }

    private static UiWidgetLocalStyleData? ParseLocalStyle(JsonObject? Obj, string Source)
    {
        if (Obj is null)
        {
            return null;
        }
        foreach (var Key in Obj.Select(P => P.Key))
        {
            if (!AllowedLocalStyleFields.Contains(Key))
            {
                throw Error("SEUI_STYLE_OVERRIDE_UNSUPPORTED", Source,
                    $"Local style override '{Key}' is not in the whitelisted override set");
            }
        }
        UiFontRole? Role = Enum.TryParse<UiFontRole>((Obj["fontRole"] as JsonValue)?.GetValue<string?>(), true, out var R) ? R : null;
        UiTextAlignment? HAlign = Enum.TryParse<UiTextAlignment>((Obj["textAlignment"] as JsonValue)?.GetValue<string?>(), true, out var HA) ? HA : null;
        UiVerticalAlignment? VAlign = Enum.TryParse<UiVerticalAlignment>((Obj["verticalAlignment"] as JsonValue)?.GetValue<string?>(), true, out var VA) ? VA : null;
        UiTextOverflow? Overflow = Enum.TryParse<UiTextOverflow>((Obj["textOverflow"] as JsonValue)?.GetValue<string?>(), true, out var OV) ? OV : null;

        return new UiWidgetLocalStyleData
        {
            BackgroundColor = (Obj["backgroundColor"] as JsonValue)?.GetValue<string?>(),
            TextColor = (Obj["textColor"] as JsonValue)?.GetValue<string?>(),
            BorderColor = (Obj["borderColor"] as JsonValue)?.GetValue<string?>(),
            BorderThickness = (Obj["borderThickness"] as JsonValue)?.GetValue<float?>(),
            CornerRadius = ReadScalar(Obj["cornerRadius"]),
            FontSize = ReadScalar(Obj["fontSize"]),
            FontRole = Role,
            TextAlignment = HAlign,
            VerticalAlignment = VAlign,
            TextOverflow = Overflow,
            Padding = Obj["padding"] is null ? null : UiStyleAsset.ParseThickness(Obj["padding"], Source),
            Opacity = (Obj["opacity"] as JsonValue)?.GetValue<float?>(),
            AccentColor = (Obj["accentColor"] as JsonValue)?.GetValue<string?>(),
        };
    }

    private static IReadOnlyDictionary<string, UiPropertyBindingData>? ParseBindings(JsonObject? Obj, string Source)
    {
        if (Obj is null)
        {
            return null;
        }
        var Map = new Dictionary<string, UiPropertyBindingData>(StringComparer.Ordinal);
        foreach (var Pair in Obj)
        {
            var StrVal = Pair.Value as JsonValue;
            string? DirectPath = null;
            var HasDirect = StrVal is not null && StrVal.TryGetValue<string>(out DirectPath);
            if (HasDirect && DirectPath is not null)
            {
                Map[Pair.Key] = new UiPropertyBindingData(DirectPath.Trim());
                continue;
            }
            var BindObj = Pair.Value as JsonObject;
            if (BindObj is not null)
            {
                var Path = (BindObj["path"] as JsonValue)?.GetValue<string?>()?.Trim();
                if (string.IsNullOrWhiteSpace(Path))
                {
                    throw Error("SEUI_BINDING_INVALID", Source, $"Binding '{Pair.Key}' requires a 'path'");
                }
                var ModeStr = (BindObj["mode"] as JsonValue)?.GetValue<string?>()?.Trim();
                var Mode = UiBindingMode.OneWay;
                if (!string.IsNullOrEmpty(ModeStr))
                {
                    if (string.Equals(ModeStr, "TwoWay", StringComparison.OrdinalIgnoreCase))
                    {
                        Mode = UiBindingMode.TwoWay;
                    }
                    else if (!string.Equals(ModeStr, "OneWay", StringComparison.OrdinalIgnoreCase))
                    {
                        throw Error("SEUI_BINDING_INVALID", Source,
                            $"Binding '{Pair.Key}' has unsupported mode '{ModeStr}' (expected 'OneWay' or 'TwoWay')");
                    }
                }
                Map[Pair.Key] = new UiPropertyBindingData(Path, Mode);
                continue;
            }
            throw Error("SEUI_BINDING_INVALID", Source, $"Binding '{Pair.Key}' must be a path string or binding object");
        }
        return Map;
    }

    private static UiCommandBindingData? ParseCommand(JsonObject? Obj)
    {
        if (Obj is null)
        {
            return null;
        }
        var Name = (Obj["name"] as JsonValue)?.GetValue<string?>()?.Trim();
        if (string.IsNullOrWhiteSpace(Name))
        {
            return null;
        }
        return new UiCommandBindingData(Name, (Obj["parameter"] as JsonValue)?.GetValue<string?>());
    }

    private static JsonObject SerializeNode(UiWidgetNode Node)
    {
        var Obj = new JsonObject
        {
            ["id"] = Node.Id,
            ["type"] = Node.Type,
        };
        if (!string.IsNullOrWhiteSpace(Node.Name))
        {
            Obj["name"] = Node.Name;
        }
        if (!string.IsNullOrWhiteSpace(Node.StyleId))
        {
            Obj["styleId"] = Node.StyleId;
        }
        if (!Node.Visible)
        {
            Obj["visible"] = false;
        }
        if (!Node.Enabled)
        {
            Obj["enabled"] = false;
        }
        if (!string.IsNullOrWhiteSpace(Node.Tooltip))
        {
            Obj["tooltip"] = Node.Tooltip;
        }
        Obj["slot"] = SerializeSlot(Node.Slot);
        var PropsJson = SerializeProps(Node.Props);
        if (PropsJson.Count > 0)
        {
            Obj["props"] = PropsJson;
        }
        if (Node.LocalStyle is not null)
        {
            var Ls = SerializeLocalStyle(Node.LocalStyle);
            if (Ls.Count > 0)
            {
                Obj["localStyle"] = Ls;
            }
        }
        if (Node.Bindings is not null && Node.Bindings.Count > 0)
        {
            var BindingsObj = new JsonObject();
            foreach (var Pair in Node.Bindings.OrderBy(P => P.Key, StringComparer.Ordinal))
            {
                BindingsObj[Pair.Key] = new JsonObject
                {
                    ["path"] = Pair.Value.Path,
                    ["mode"] = Pair.Value.Mode.ToString(),
                };
            }
            Obj["bindings"] = BindingsObj;
        }
        if (Node.Command is not null)
        {
            var CmdObj = new JsonObject
            {
                ["name"] = Node.Command.Name,
            };
            if (!string.IsNullOrWhiteSpace(Node.Command.Parameter))
            {
                CmdObj["parameter"] = Node.Command.Parameter;
            }
            Obj["command"] = CmdObj;
        }
        if (Node.Behaviors.Count > 0)
        {
            var BehaviorArray = new JsonArray();
            for (var Index = 0; Index < Node.Behaviors.Count; Index++)
            {
                var Behavior = Node.Behaviors[Index];
                var BehaviorObj = new JsonObject
                {
                    ["type"] = Behavior.TypeId,
                };
                if (Behavior.Properties is not null && Behavior.Properties.Count > 0)
                {
                    var PropsObj = new JsonObject();
                    foreach (var Pair in Behavior.Properties.OrderBy(P => P.Key, StringComparer.Ordinal))
                    {
                        PropsObj[Pair.Key] = Pair.Value;
                    }
                    BehaviorObj["props"] = PropsObj;
                }
                BehaviorArray.Add(BehaviorObj);
            }
            Obj["behaviors"] = BehaviorArray;
        }
        if (Node.Children.Count > 0)
        {
            Obj["children"] = new JsonArray(Node.Children.Select(C => (JsonNode)SerializeNode(C)).ToArray());
        }
        return Obj;
    }

    private static JsonObject SerializeSlot(UiWidgetSlotData Slot)
    {
        var Obj = new JsonObject
        {
            ["widthMode"] = Slot.WidthMode,
            ["width"] = Slot.Width,
            ["heightMode"] = Slot.HeightMode,
            ["height"] = Slot.Height,
            ["horizontalAlignment"] = Slot.HorizontalAlignment.ToString(),
            ["verticalAlignment"] = Slot.VerticalAlignment.ToString(),
        };
        if (Slot.Margin != UiThickness.Zero)
        {
            Obj["margin"] = UiStyleAsset.SerializeThickness(Slot.Margin);
        }
        if (Slot.AnchorX != 0.0f)
        {
            Obj["anchorX"] = Slot.AnchorX;
        }
        if (Slot.AnchorY != 0.0f)
        {
            Obj["anchorY"] = Slot.AnchorY;
        }
        if (Slot.OffsetX != 0.0f)
        {
            Obj["offsetX"] = Slot.OffsetX;
        }
        if (Slot.OffsetY != 0.0f)
        {
            Obj["offsetY"] = Slot.OffsetY;
        }
        if (Slot.ClipContent)
        {
            Obj["clipContent"] = true;
        }
        if (Slot.ZOrder != 0)
        {
            Obj["zOrder"] = Slot.ZOrder;
        }
        return Obj;
    }

    private static JsonObject SerializeProps(UiWidgetPropsData Props)
    {
        var Obj = new JsonObject();
        if (Props.Text is not null)
        {
            Obj["text"] = Props.Text;
        }
        if (Props.Placeholder is not null)
        {
            Obj["placeholder"] = Props.Placeholder;
        }
        if (Props.ImageAsset is not null)
        {
            Obj["imageAsset"] = Props.ImageAsset;
        }
        if (Props.NineSliceMargins.HasValue)
        {
            Obj["nineSliceMargins"] = UiStyleAsset.SerializeThickness(Props.NineSliceMargins.Value);
        }
        if (Props.PreserveAspect.HasValue)
        {
            Obj["preserveAspect"] = Props.PreserveAspect.Value;
        }
        if (Props.Gap.HasValue)
        {
            Obj["gap"] = Props.Gap.Value;
        }
        if (Props.Columns.HasValue)
        {
            Obj["columns"] = Props.Columns.Value;
        }
        if (Props.ItemHeight.HasValue)
        {
            Obj["itemHeight"] = Props.ItemHeight.Value;
        }
        if (Props.Padding.HasValue)
        {
            Obj["padding"] = UiStyleAsset.SerializeThickness(Props.Padding.Value);
        }
        if (Props.AllowVertical.HasValue)
        {
            Obj["allowVertical"] = Props.AllowVertical.Value;
        }
        if (Props.AllowHorizontal.HasValue)
        {
            Obj["allowHorizontal"] = Props.AllowHorizontal.Value;
        }
        if (!string.IsNullOrWhiteSpace(Props.Orientation))
        {
            Obj["orientation"] = Props.Orientation;
        }
        if (Props.SplitRatio.HasValue)
        {
            Obj["splitRatio"] = Props.SplitRatio.Value;
        }
        if (Props.MinFirstSize.HasValue)
        {
            Obj["minFirstSize"] = Props.MinFirstSize.Value;
        }
        if (Props.MinSecondSize.HasValue)
        {
            Obj["minSecondSize"] = Props.MinSecondSize.Value;
        }
        if (Props.Min.HasValue)
        {
            Obj["min"] = Props.Min.Value;
        }
        if (Props.Max.HasValue)
        {
            Obj["max"] = Props.Max.Value;
        }
        if (Props.Step.HasValue)
        {
            Obj["step"] = Props.Step.Value;
        }
        if (Props.Value.HasValue)
        {
            Obj["value"] = Props.Value.Value;
        }
        if (Props.Checked.HasValue)
        {
            Obj["checked"] = Props.Checked.Value;
        }
        if (Props.ShowValueText.HasValue)
        {
            Obj["showValueText"] = Props.ShowValueText.Value;
        }
        if (Props.ShowPercentage.HasValue)
        {
            Obj["showPercentage"] = Props.ShowPercentage.Value;
        }
        if (Props.AllowAlpha.HasValue)
        {
            Obj["allowAlpha"] = Props.AllowAlpha.Value;
        }
        if (Props.Options is not null && Props.Options.Count > 0)
        {
            var Opts = new JsonArray();
            foreach (var Option in Props.Options)
            {
                Opts.Add(new JsonObject
                {
                    ["value"] = Option.Value,
                    ["label"] = Option.Label,
                });
            }
            Obj["options"] = Opts;
        }
        if (Props.ComponentAsset is not null)
        {
            Obj["componentAsset"] = Props.ComponentAsset;
        }
        if (Props.SlotName is not null)
        {
            Obj["slotName"] = Props.SlotName;
        }
        if (Props.CustomWidgetType is not null)
        {
            Obj["customWidgetType"] = Props.CustomWidgetType;
        }
        if (Props.ConditionPath is not null)
        {
            Obj["conditionPath"] = Props.ConditionPath;
        }
        if (Props.ItemsPath is not null)
        {
            Obj["itemsPath"] = Props.ItemsPath;
        }
        if (Props.ParameterOverrides is not null && Props.ParameterOverrides.Count > 0)
        {
            var Ov = new JsonObject();
            foreach (var Pair in Props.ParameterOverrides.OrderBy(P => P.Key, StringComparer.Ordinal))
            {
                Ov[Pair.Key] = Pair.Value;
            }
            Obj["parameterOverrides"] = Ov;
        }
        return Obj;
    }

    private static JsonObject SerializeLocalStyle(UiWidgetLocalStyleData Style)
    {
        var Obj = new JsonObject();
        if (!string.IsNullOrWhiteSpace(Style.BackgroundColor))
        {
            Obj["backgroundColor"] = Style.BackgroundColor;
        }
        if (!string.IsNullOrWhiteSpace(Style.TextColor))
        {
            Obj["textColor"] = Style.TextColor;
        }
        if (!string.IsNullOrWhiteSpace(Style.BorderColor))
        {
            Obj["borderColor"] = Style.BorderColor;
        }
        if (Style.BorderThickness.HasValue)
        {
            Obj["borderThickness"] = Style.BorderThickness.Value;
        }
        if (!string.IsNullOrWhiteSpace(Style.CornerRadius))
        {
            Obj["cornerRadius"] = Style.CornerRadius;
        }
        if (!string.IsNullOrWhiteSpace(Style.FontSize))
        {
            Obj["fontSize"] = Style.FontSize;
        }
        if (Style.FontRole.HasValue)
        {
            Obj["fontRole"] = Style.FontRole.Value.ToString();
        }
        if (Style.TextAlignment.HasValue)
        {
            Obj["textAlignment"] = Style.TextAlignment.Value.ToString();
        }
        if (Style.VerticalAlignment.HasValue)
        {
            Obj["verticalAlignment"] = Style.VerticalAlignment.Value.ToString();
        }
        if (Style.TextOverflow.HasValue)
        {
            Obj["textOverflow"] = Style.TextOverflow.Value.ToString();
        }
        if (Style.Padding.HasValue)
        {
            Obj["padding"] = UiStyleAsset.SerializeThickness(Style.Padding.Value);
        }
        if (Style.Opacity.HasValue)
        {
            Obj["opacity"] = Style.Opacity.Value;
        }
        if (!string.IsNullOrWhiteSpace(Style.AccentColor))
        {
            Obj["accentColor"] = Style.AccentColor;
        }
        return Obj;
    }

    private static UiThickness ParseThicknessOrZero(JsonNode? Node)
    {
        if (Node is null)
        {
            return UiThickness.Zero;
        }
        return UiStyleAsset.ParseThickness(Node, "slot") ?? UiThickness.Zero;
    }

    private static string? ReadScalar(JsonNode? Node)
    {
        var Val = Node as JsonValue;
        if (Val is null)
        {
            return null;
        }
        string? Str;
        if (Val.TryGetValue<string>(out Str))
        {
            return Str;
        }
        double Num;
        if (Val.TryGetValue<double>(out Num))
        {
            return Num.ToString("0.###", CultureInfo.InvariantCulture);
        }
        return null;
    }

    private static InvalidDataException Error(string Code, string Source, string Message)
    {
        return new InvalidDataException($"{Code}: {Source}: {Message}");
    }

    private static IReadOnlyList<UiAnimationClipData> ParseAnimations(JsonNode? Node, string Source)
    {
        if (Node is null)
        {
            return Array.Empty<UiAnimationClipData>();
        }
        var Arr = Node as JsonArray;
        if (Arr is null)
        {
            throw Error("SEUI_ANIMATION_INVALID", Source, "'animations' must be a JSON array");
        }
        var Clips = new List<UiAnimationClipData>(Arr.Count);
        var SeenClipNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ClipItem in Arr)
        {
            var ClipObj = ClipItem as JsonObject;
            if (ClipObj is null)
            {
                throw Error("SEUI_ANIMATION_INVALID", Source, "Each entry in 'animations' must be a JSON object");
            }
            var ClipName = (ClipObj["name"] as JsonValue)?.GetValue<string?>()?.Trim();
            if (string.IsNullOrWhiteSpace(ClipName))
            {
                throw Error("SEUI_ANIMATION_INVALID", Source, "Animation clip requires a non-empty 'name'");
            }
            if (!SeenClipNames.Add(ClipName))
            {
                throw Error("SEUI_ANIMATION_INVALID", Source, $"Duplicate animation clip '{ClipName}'");
            }
            var Duration = (ClipObj["duration"] as JsonValue)?.GetValue<float?>() ?? 0.35f;
            if (!float.IsFinite(Duration) || Duration <= 0.0f)
            {
                throw Error("SEUI_ANIMATION_INVALID", Source, $"Animation clip '{ClipName}' duration must be positive");
            }
            var Loop = (ClipObj["loop"] as JsonValue)?.GetValue<bool?>() ?? false;
            var AutoPlay = (ClipObj["autoPlay"] as JsonValue)?.GetValue<bool?>() ?? false;
            var Tracks = new List<UiAnimationTrackData>();
            var TracksArr = ClipObj["tracks"] as JsonArray;
            if (TracksArr is not null)
            {
                foreach (var TrackItem in TracksArr)
                {
                    var TrackObj = TrackItem as JsonObject;
                    if (TrackObj is null)
                    {
                        throw Error("SEUI_ANIMATION_INVALID", Source, $"Animation clip '{ClipName}' track must be an object");
                    }
                    var TargetId = (TrackObj["targetId"] as JsonValue)?.GetValue<string?>()?.Trim();
                    var Property = (TrackObj["property"] as JsonValue)?.GetValue<string?>()?.Trim();
                    if (string.IsNullOrWhiteSpace(TargetId) || string.IsNullOrWhiteSpace(Property))
                    {
                        throw Error("SEUI_ANIMATION_INVALID", Source, $"Animation track in '{ClipName}' requires 'targetId' and 'property'");
                    }
                    var Keyframes = new List<UiAnimationKeyframeData>();
                    var KeysArr = TrackObj["keyframes"] as JsonArray;
                    if (KeysArr is not null)
                    {
                        foreach (var KeyItem in KeysArr)
                        {
                            var KeyObj = KeyItem as JsonObject;
                            if (KeyObj is null)
                            {
                                throw Error("SEUI_ANIMATION_INVALID", Source, $"Animation keyframe in '{ClipName}' must be an object");
                            }
                            var Time = (KeyObj["time"] as JsonValue)?.GetValue<float?>() ?? 0.0f;
                            if (!float.IsFinite(Time) || Time < 0.0f)
                            {
                                throw Error("SEUI_ANIMATION_INVALID", Source, $"Keyframe time in '{ClipName}' must be >= 0");
                            }
                            var Val = (KeyObj["value"] as JsonValue)?.GetValue<float?>();
                            var ColorVal = (KeyObj["color"] as JsonValue)?.GetValue<string?>();
                            var Easing = (KeyObj["easing"] as JsonValue)?.GetValue<string?>()?.Trim() ?? "SmoothStep";
                            Keyframes.Add(new UiAnimationKeyframeData(Time, Val, ColorVal, Easing));
                        }
                    }
                    Tracks.Add(new UiAnimationTrackData(TargetId, Property, Keyframes));
                }
            }
            Clips.Add(new UiAnimationClipData(ClipName, Duration, Loop, AutoPlay, Tracks));
        }
        return Clips;
    }

    private static JsonArray SerializeAnimations(IReadOnlyList<UiAnimationClipData> Clips)
    {
        var Arr = new JsonArray();
        for (var Index = 0; Index < Clips.Count; Index++)
        {
            var Clip = Clips[Index];
            var ClipObj = new JsonObject
            {
                ["name"] = Clip.Name,
                ["duration"] = Clip.Duration,
            };
            if (Clip.Loop)
            {
                ClipObj["loop"] = true;
            }
            if (Clip.AutoPlay)
            {
                ClipObj["autoPlay"] = true;
            }
            var TrackList = Clip.Tracks ?? Array.Empty<UiAnimationTrackData>();
            var TracksArr = new JsonArray();
            for (var TrackIndex = 0; TrackIndex < TrackList.Count; TrackIndex++)
            {
                var Track = TrackList[TrackIndex];
                var KeysArr = new JsonArray();
                for (var KeyIndex = 0; KeyIndex < Track.Keyframes.Count; KeyIndex++)
                {
                    var Keyframe = Track.Keyframes[KeyIndex];
                    var KeyObj = new JsonObject
                    {
                        ["time"] = Keyframe.Time,
                    };
                    if (Keyframe.Value.HasValue)
                    {
                        KeyObj["value"] = Keyframe.Value.Value;
                    }
                    if (!string.IsNullOrWhiteSpace(Keyframe.Color))
                    {
                        KeyObj["color"] = Keyframe.Color;
                    }
                    if (!string.IsNullOrWhiteSpace(Keyframe.Easing) &&
                        !string.Equals(Keyframe.Easing, "SmoothStep", StringComparison.Ordinal))
                    {
                        KeyObj["easing"] = Keyframe.Easing;
                    }
                    KeysArr.Add(KeyObj);
                }
                TracksArr.Add(new JsonObject
                {
                    ["targetId"] = Track.TargetId,
                    ["property"] = Track.Property,
                    ["keyframes"] = KeysArr,
                });
            }
            ClipObj["tracks"] = TracksArr;
            Arr.Add(ClipObj);
        }
        return Arr;
    }
}
