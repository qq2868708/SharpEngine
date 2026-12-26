using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.Components;
using SharpEngine.Settings;
using SharpEngine.UI;

namespace SharpEngine.Editor;

public sealed partial class EditorRuntime
{
    private readonly HashSet<string> CollapsedSettingsStructures = new(StringComparer.Ordinal);

    private static bool IsSettingsNumericType(Type Type)
    {
        Type = Nullable.GetUnderlyingType(Type) ?? Type;
        return Type == typeof(System.Numerics.Vector2) || Type == typeof(System.Numerics.Vector3) ||
            Type == typeof(System.Numerics.Vector4) || Type == typeof(System.Numerics.Quaternion) ||
            Type == typeof(Color);
    }

    private PanelWidget BuildSettingsStructureWidget(
        DevelopmentSettingsDescriptor Descriptor,
        string FieldPath,
        string[] Path,
        string Label,
        float CumulativeLeftInset,
        Action<VerticalStackWidget, float> BuildMembers)
    {
        var Key = Descriptor.Attribute.Scope + ":" + Descriptor.Attribute.Id + ":" +
            FieldPath + ":" + JsonSerializer.Serialize(Path);
        var Id = "setting-struct-" + Uri.EscapeDataString(Key);
        var Expanded = !CollapsedSettingsStructures.Contains(Key);
        var Payload = new JsonObject
        {
            ["scope"] = Descriptor.Attribute.Scope.ToString(),
            ["key"] = Key,
        };
        var FoldAction = "editor.settings-structure-fold:" + Uri.EscapeDataString(Payload.ToJsonString());
        var InnerLeftInset = CumulativeLeftInset + SettingsGroupCardPaddingLeft;

        var Container = new PanelWidget
        {
            Id = Id,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = SettingsGroupBackgroundColor,
                BorderColor = SettingsGroupBorderColor,
                BorderThickness = 1.0f,
                CornerRadius = 4.0f,
                Padding = new UiThickness(SettingsGroupCardPaddingLeft, 6.0f, 8.0f, 6.0f),
            },
        };

        var Stack = new VerticalStackWidget
        {
            Gap = 5.0f,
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
        Header.AddChild(CreateSettingsSectionToggleButton(
            Id + "-toggle",
            Label,
            Expanded,
            FoldAction,
            InnerLeftInset,
            () => HandleSettingsStructureAction(FoldAction)));
        Stack.AddChild(Header);

        if (Expanded)
        {
            var MembersStack = new VerticalStackWidget
            {
                Gap = 5.0f,
                Padding = new UiThickness(SettingsGroupChildrenIndent, 2.0f, 0.0f, 0.0f),
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
            };
            BuildMembers(MembersStack, InnerLeftInset + SettingsGroupChildrenIndent);
            Stack.AddChild(MembersStack);
        }

        Container.AddChild(Stack);
        return Container;
    }

    private bool HandleSettingsStructureAction(string Action)
    {
        if (HandleSettingsNumericAction(Action))
        {
            return true;
        }
        const string Prefix = "editor.settings-structure-fold:";
        if (!Action.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }
        var Payload = JsonNode.Parse(Uri.UnescapeDataString(Action[Prefix.Length..]))!.AsObject();
        var Scope = Enum.Parse<SettingsScope>(Payload["scope"]!.GetValue<string>());
        var Key = Payload["key"]!.GetValue<string>();
        if (!CollapsedSettingsStructures.Add(Key))
        {
            CollapsedSettingsStructures.Remove(Key);
        }
        SettingsInspectorRevision++;
        RefreshSettingsWindow(Scope);
        MarkExtensionUiDirty();
        return true;
    }

    private UiWidget BuildSettingsNumericValueWidget(
        DevelopmentSettingsDescriptor Descriptor,
        string FieldPath,
        string[] Path,
        string Label,
        Type Type,
        JsonNode? Value,
        JsonNode? Root,
        string Id,
        float CumulativeLeftInset,
        string? Description = null)
    {
        string Binding(string Operation)
        {
            return "editor.settings-numeric:" + Uri.EscapeDataString(new JsonObject
            {
                ["scope"] = Descriptor.Attribute.Scope.ToString(),
                ["page"] = Descriptor.Attribute.Id,
                ["field"] = FieldPath,
                ["path"] = new JsonArray(Path.Select(Segment =>
                    (JsonNode?)JsonValue.Create(Segment)).ToArray()),
                ["expected"] = MapEditing.Fingerprint(Root),
                ["operation"] = Operation,
            }.ToJsonString()) + ":";
        }
        var EffectiveType = Nullable.GetUnderlyingType(Type) ?? Type;
        return BuildSettingsJsonValueRowWidget(
            Label,
            Id,
            EffectiveType,
            Value,
            CumulativeLeftInset,
            Binding(EffectiveType == typeof(Color) ? "color" : "value"),
            Axis => Binding("axis," + Axis.ToString(CultureInfo.InvariantCulture)),
            Binding("color"),
            HandledAction => HandleSettingsNumericAction(HandledAction),
            Description);
    }

    private bool HandleSettingsNumericAction(string Action)
    {
        const string Prefix = "editor.settings-numeric:";
        if (!Action.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }
        SettingsScope? ResolvedScope = null;
        try
        {
            var Parts = Action[Prefix.Length..].Split(':', 2);
            var Payload = JsonNode.Parse(Uri.UnescapeDataString(Parts[0]))!.AsObject();
            var Scope = Enum.Parse<SettingsScope>(Payload["scope"]!.GetValue<string>());
            ResolvedScope = Scope;
            var Id = Payload["page"]!.GetValue<string>();
            var FieldPath = Payload["field"]!.GetValue<string>();
            var Descriptor = _developmentSettings!.Find(Scope, Id) ??
                throw new InvalidDataException("Unknown settings page");
            var (Type, Value) = ResolveSettingsField(Descriptor, FieldPath);
            var Root = JsonNode.Parse(_developmentSettings.EditorValue(Type, Value));
            if (MapEditing.Fingerprint(Root) != Payload["expected"]!.GetValue<string>())
            {
                throw new InvalidDataException("REVISION_CONFLICT: settings value changed while editing");
            }
            var Path = Payload["path"]!.AsArray().Select(Node => Node!.GetValue<string>()).ToArray();
            var Wrapper = new JsonObject
            {
                ["value"] = Root,
            };
            MapEditing.SetValue(Wrapper, new[] { "value" }.Concat(Path).ToArray(),
                Payload["operation"]!.GetValue<string>(), Parts.Length > 1 ? Parts[1] : string.Empty,
                Type, GetSettingsMemberType);
            var Updated = _developmentSettings.TrySet(Scope, Id, FieldPath,
                Wrapper["value"]?.ToJsonString() ?? "null", out var Error);
            if (!Updated)
            {
                throw new InvalidDataException(Error);
            }
            SettingsFeedbackOverrides.Remove(Scope);
            SettingsInspectorRevision++;
            if (!SettingsValueEditing.Contains(Scope))
            {
                RefreshSettingsWindow(Scope);
            }
            else
            {
                SettingsCollectionRefreshPending.Add(Scope);
            }
            MarkExtensionUiDirty();
        }
        catch (Exception Error) when (Error is ArgumentException or InvalidOperationException or
            InvalidDataException or JsonException or FormatException or OverflowException)
        {
            SetStatus(Error.Message);
            if (ResolvedScope.HasValue)
            {
                SettingsFeedbackOverrides[ResolvedScope.Value] = Error.Message;
                SettingsViewRevision++;
                if (!SettingsValueEditing.Contains(ResolvedScope.Value))
                {
                    RefreshSettingsWindow(ResolvedScope.Value);
                }
            }
        }
        return true;
    }
}
