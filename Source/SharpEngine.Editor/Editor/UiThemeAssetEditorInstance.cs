using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Editor.Layout;
using SharpEngine.UI;

namespace SharpEngine.Editor;

internal sealed class UiThemeAssetEditorInstance : IAssetEditorInstance
{
    private readonly EditorAssetOpenContext Context;
    private readonly TextAssetAuthoringDocument Document;
    private readonly string SlotId;
    private readonly UiHost CanvasHost;
    private UiThemeAsset? CurrentTheme;
    private string LastPreviewSignature = string.Empty;
    private readonly Dictionary<string, (string Signature, string Markup)> PaneMarkupCache = new(StringComparer.Ordinal);

    public UiThemeAssetEditorInstance(EditorAssetOpenContext Context)
    {
        this.Context = Context;
        Document = new TextAssetAuthoringDocument(Context.Asset, Context.Path, ValidateThemeSource);
        SlotId = "ui-theme:" + Context.EditorRootId;
        CanvasHost = new UiHost(Context.EditorRootId, SlotId);
        CanvasHost.TexturePathResolver = UriOrPath => UiEditorHostBridge.ResolveTexturePath(Context.Runtime.Assets, UriOrPath);
        Context.Runtime.NativeCanvases.Register(SlotId, CanvasHost);
        SyncFromDocument();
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
            return "ui-theme-editor";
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

    public IReadOnlyList<AssetEditorPaneDefinition> Panes { get; } =
    [
        new("preview", "Preview", false),
        new("tokens", "Tokens"),
        new("diagnostics", "Diagnostics"),
        new("source", "Source"),
    ];

    public IReadOnlyList<AssetEditorCommandDefinition> Commands { get; } =
    [
        new("undo", "Undo", "Edit", 100, "reset", true),
        new("redo", "Redo", "Edit", 110, "reset", true),
        new("add-color", "Add Color Token", "Tokens", 200, "add", true),
        new("add-font-size", "Add Font Size", "Tokens", 210),
        new("add-radius", "Add Radius Token", "Tokens", 220),
        new("add-spacing", "Add Spacing Token", "Tokens", 230),
    ];

    public EditorLayoutDocument CreateDefaultLayout()
    {
        var Layout = AssetEditorInstanceUtilities.CreateDocumentLayout("preview", "tokens", "diagnostics", "source");
        Layout.MainHost.Root.Ratio = 0.64f;
        return Layout;
    }

    public bool CanExecuteCommand(string CommandId)
    {
        return CommandId switch
        {
            "undo" => !IsReadOnly && Document.CanUndo,
            "redo" => !IsReadOnly && Document.CanRedo,
            "add-color" or "add-font-size" or "add-radius" or "add-spacing" => !IsReadOnly && CurrentTheme is not null,
            _ => false,
        };
    }

    public void ExecuteCommand(string CommandId)
    {
        if (CommandId == "undo")
        {
            if (Document.Undo())
            {
                SyncFromDocument();
            }
            return;
        }
        if (CommandId == "redo")
        {
            if (Document.Redo())
            {
                SyncFromDocument();
            }
            return;
        }
        if (IsReadOnly || CurrentTheme is null)
        {
            return;
        }

        if (CommandId == "add-color")
        {
            EditTheme(Theme =>
            {
                var Colors = new Dictionary<string, string>(Theme.Colors, StringComparer.Ordinal);
                var Key = NextUniqueKey(Colors.Keys, "color.custom");
                Colors[Key] = "#58A6FFFF";
                return UiThemeAsset.Create(Theme.Name, Colors, Theme.FontSizes, Theme.Radii, Theme.Spacing);
            });
        }
        else if (CommandId == "add-font-size")
        {
            EditTheme(Theme =>
            {
                var FontSizes = new Dictionary<string, float>(Theme.FontSizes, StringComparer.Ordinal);
                var Key = NextUniqueKey(FontSizes.Keys, "size.custom");
                FontSizes[Key] = 16.0f;
                return UiThemeAsset.Create(Theme.Name, Theme.Colors, FontSizes, Theme.Radii, Theme.Spacing);
            });
        }
        else if (CommandId == "add-radius")
        {
            EditTheme(Theme =>
            {
                var Radii = new Dictionary<string, float>(Theme.Radii, StringComparer.Ordinal);
                var Key = NextUniqueKey(Radii.Keys, "radius.custom");
                Radii[Key] = 8.0f;
                return UiThemeAsset.Create(Theme.Name, Theme.Colors, Theme.FontSizes, Radii, Theme.Spacing);
            });
        }
        else if (CommandId == "add-spacing")
        {
            EditTheme(Theme =>
            {
                var Spacing = new Dictionary<string, float>(Theme.Spacing, StringComparer.Ordinal);
                var Key = NextUniqueKey(Spacing.Keys, "space.custom");
                Spacing[Key] = 10.0f;
                return UiThemeAsset.Create(Theme.Name, Theme.Colors, Theme.FontSizes, Theme.Radii, Spacing);
            });
        }
    }

    public bool TryHandleAction(string Action)
    {
        if (IsReadOnly || CurrentTheme is null)
        {
            return false;
        }

        const string NamePrefix = "editor.uitheme-name:";
        if (Action.StartsWith(NamePrefix, StringComparison.Ordinal))
        {
            var NextName = Action[NamePrefix.Length..].Trim();
            if (!string.IsNullOrWhiteSpace(NextName))
            {
                EditTheme(Theme => UiThemeAsset.Create(NextName, Theme.Colors, Theme.FontSizes, Theme.Radii, Theme.Spacing));
            }
            return true;
        }

        const string ColorPrefix = "editor.uitheme-color:";
        if (Action.StartsWith(ColorPrefix, StringComparison.Ordinal))
        {
            var Payload = Action[ColorPrefix.Length..];
            var Sep = Payload.IndexOf(':');
            if (Sep > 0)
            {
                var Key = Uri.UnescapeDataString(Payload[..Sep]);
                var Hex = Payload[(Sep + 1)..].Trim();
                EditTheme(Theme =>
                {
                    var Colors = new Dictionary<string, string>(Theme.Colors, StringComparer.Ordinal);
                    Colors[Key] = Hex;
                    return UiThemeAsset.Create(Theme.Name, Colors, Theme.FontSizes, Theme.Radii, Theme.Spacing);
                });
            }
            return true;
        }

        const string DelColorPrefix = "editor.uitheme-del-color:";
        if (Action.StartsWith(DelColorPrefix, StringComparison.Ordinal))
        {
            var Key = Uri.UnescapeDataString(Action[DelColorPrefix.Length..]);
            EditTheme(Theme =>
            {
                var Colors = new Dictionary<string, string>(Theme.Colors, StringComparer.Ordinal);
                Colors.Remove(Key);
                return UiThemeAsset.Create(Theme.Name, Colors, Theme.FontSizes, Theme.Radii, Theme.Spacing);
            });
            return true;
        }

        const string ScalarPrefix = "editor.uitheme-scalar:";
        if (Action.StartsWith(ScalarPrefix, StringComparison.Ordinal))
        {
            var Parts = Action[ScalarPrefix.Length..].Split(':', 3);
            if (Parts.Length == 3)
            {
                var Group = Parts[0];
                var Key = Uri.UnescapeDataString(Parts[1]);
                float Parsed;
                if (float.TryParse(Parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out Parsed) && float.IsFinite(Parsed))
                {
                    EditTheme(Theme => UpdateScalarGroup(Theme, Group, Key, Parsed));
                }
            }
            return true;
        }

        const string DelScalarPrefix = "editor.uitheme-del-scalar:";
        if (Action.StartsWith(DelScalarPrefix, StringComparison.Ordinal))
        {
            var Parts = Action[DelScalarPrefix.Length..].Split(':', 2);
            if (Parts.Length == 2)
            {
                var Group = Parts[0];
                var Key = Uri.UnescapeDataString(Parts[1]);
                EditTheme(Theme => RemoveScalarKey(Theme, Group, Key));
            }
            return true;
        }

        return false;
    }

    public string BuildPaneMarkup(string PaneId)
    {
        var Signature = PaneId switch
        {
            "preview" => SlotId,
            "tokens" => $"{Document.Revision}|{IsReadOnly}|{Asset.Id}",
            "diagnostics" => $"{Document.Revision}|{Document.Diagnostics.Count}",
            "source" => Document.Revision.ToString(CultureInfo.InvariantCulture),
            _ => string.Empty,
        };
        (string Signature, string Markup) Cached;
        if (PaneMarkupCache.TryGetValue(PaneId, out Cached) && string.Equals(Cached.Signature, Signature, StringComparison.Ordinal))
        {
            return Cached.Markup;
        }
        var Markup = PaneId switch
        {
            "preview" => BuildPreviewPane(),
            "tokens" => BuildTokensPane(),
            "diagnostics" => AssetEditorInstanceUtilities.Diagnostics(Document.Diagnostics),
            "source" => AssetEditorInstanceUtilities.Source(Document.Source),
            _ => string.Empty,
        };
        PaneMarkupCache[PaneId] = (Signature, Markup);
        return Markup;
    }

    public void Save()
    {
        Document.Save();
        SyncFromDocument();
    }

    public void Update(float DeltaSeconds)
    {
        UiEditorHostBridge.UpdateCanvasHost(Context, CanvasHost, "uiThemePreviewCanvas", DeltaSeconds, 960.0f, 640.0f);
    }

    public JsonObject Describe()
    {
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["editorId"] = EditorId,
            ["assetId"] = Asset.Id,
            ["dirty"] = IsDirty,
            ["readOnly"] = IsReadOnly,
            ["documentRevision"] = Document.Revision,
            ["name"] = CurrentTheme?.Name ?? Asset.Name,
            ["colorCount"] = CurrentTheme?.Colors.Count ?? 0,
            ["fontSizeCount"] = CurrentTheme?.FontSizes.Count ?? 0,
            ["radiusCount"] = CurrentTheme?.Radii.Count ?? 0,
            ["spacingCount"] = CurrentTheme?.Spacing.Count ?? 0,
            ["diagnosticCount"] = Document.Diagnostics.Count,
            ["canvasSlotId"] = SlotId,
        };
    }

    public void Dispose()
    {
        Context.Runtime.NativeCanvases.Unregister(SlotId);
    }

    private string BuildPreviewPane()
    {
        return "<div class=\"viewport3d\"><viewport id=\"uiThemePreviewCanvas\" data-native-ui-canvas=\"" +
            AssetEditorInstanceUtilities.EscapeAttribute(SlotId) +
            "\" tabindex=\"0\" /></div>";
    }

    private string BuildTokensPane()
    {
        if (CurrentTheme is null)
        {
            return "<div class=\"ui-editor-empty\">Theme JSON has syntax or schema errors. See Diagnostics.</div>";
        }
        var Markup = new StringBuilder("<div class=\"asset-inspector\">");

        AssetEditorInstanceUtilities.AppendSectionCardStart(Markup, "Identity");
        Markup.Append("<div class=\"ui-section-body\">");
        Markup.Append(AssetEditorInstanceUtilities.ReadOnlyField("Asset ID", Asset.Id))
            .Append(AssetEditorInstanceUtilities.Field("Theme Name", CurrentTheme.Name, "editor.uitheme-name:", IsReadOnly, Id: "uiThemeNameInput"));
        Markup.Append("</div>");
        AssetEditorInstanceUtilities.AppendSectionCardEnd(Markup);

        var AddColorButton = IsReadOnly
            ? null
            : UiEditorHostBridge.BuildButton(
                "uiThemeAddColor",
                "+ Add",
                "editor.asset-command:add-color",
                true,
                "asset-button ui-btn-compact");
        AssetEditorInstanceUtilities.AppendSectionCardStart(
            Markup,
            "Colors",
            CurrentTheme.Colors.Count.ToString(CultureInfo.InvariantCulture),
            AddColorButton);
        Markup.Append("<div class=\"ui-section-body\">");
        if (CurrentTheme.Colors.Count == 0)
        {
            Markup.Append("<div class=\"ui-section-empty\">No color tokens defined.</div>");
        }
        else
        {
            foreach (var Pair in CurrentTheme.Colors.OrderBy(Entry => Entry.Key, StringComparer.Ordinal))
            {
                var EncKey = Uri.EscapeDataString(Pair.Key);
                var ParsedColor = UiColor.Parse(Pair.Value, UiColor.White);
                var SafeParsedHex = $"#{ParsedColor.R:X2}{ParsedColor.G:X2}{ParsedColor.B:X2}{ParsedColor.A:X2}";
                Markup.Append("<div class=\"ui-token-row\">");
                Markup.Append("<div class=\"ui-color-swatch-chip\" style=\"background-color:")
                    .Append(SafeParsedHex)
                    .Append(";\"></div>");
                Markup.Append("<label class=\"ui-token-label\" title=\"")
                    .Append(AssetEditorInstanceUtilities.EscapeAttribute(Pair.Key))
                    .Append("\">")
                    .Append(AssetEditorInstanceUtilities.Escape(Pair.Key))
                    .Append("</label>");
                Markup.Append("<div class=\"ui-token-editor\">");
                Markup.Append(UiValueEditors.Input(new UiValueInput(
                    "uiThemeColor-" + EncKey,
                    Pair.Value,
                    "editor.uitheme-color:" + EncKey + ":",
                    IsReadOnly,
                    "text")));
                Markup.Append("</div>");
                if (!IsReadOnly)
                {
                    Markup.Append(AssetEditorInstanceUtilities.BuildActionButton(
                        "uiThemeDelColor-" + EncKey,
                        "\u00D7",
                        "editor.uitheme-del-color:" + EncKey,
                        true,
                        "ui-icon-btn-danger",
                        "Remove " + Pair.Key));
                }
                Markup.Append("</div>");
            }
        }
        Markup.Append("</div>");
        AssetEditorInstanceUtilities.AppendSectionCardEnd(Markup);

        AppendScalarGroup(Markup, "Font Sizes", "fontSizes", CurrentTheme.FontSizes, "uiThemeAddFontSize", "add-font-size");
        AppendScalarGroup(Markup, "Corner Radii", "radii", CurrentTheme.Radii, "uiThemeAddRadius", "add-radius");
        AppendScalarGroup(Markup, "Spacing", "spacing", CurrentTheme.Spacing, "uiThemeAddSpacing", "add-spacing");
        Markup.Append("</div>");
        return Markup.ToString();
    }

    private void AppendScalarGroup(
        StringBuilder Markup,
        string TitleLabel,
        string GroupKey,
        IReadOnlyDictionary<string, float> Values,
        string AddButtonId,
        string AddCommandId)
    {
        var AddButton = IsReadOnly
            ? null
            : UiEditorHostBridge.BuildButton(
                AddButtonId,
                "+ Add",
                "editor.asset-command:" + AddCommandId,
                true,
                "asset-button ui-btn-compact");
        AssetEditorInstanceUtilities.AppendSectionCardStart(
            Markup,
            TitleLabel,
            Values.Count.ToString(CultureInfo.InvariantCulture),
            AddButton);
        Markup.Append("<div class=\"ui-section-body\">");
        if (Values.Count == 0)
        {
            Markup.Append("<div class=\"ui-section-empty\">No tokens defined.</div>");
        }
        else
        {
            foreach (var Pair in Values.OrderBy(Entry => Entry.Key, StringComparer.Ordinal))
            {
                var EncKey = Uri.EscapeDataString(Pair.Key);
                Markup.Append("<div class=\"ui-token-row\">");
                Markup.Append("<label class=\"ui-token-label\" title=\"")
                    .Append(AssetEditorInstanceUtilities.EscapeAttribute(Pair.Key))
                    .Append("\">")
                    .Append(AssetEditorInstanceUtilities.Escape(Pair.Key))
                    .Append("</label>");
                Markup.Append("<div class=\"ui-token-editor\">");
                Markup.Append(UiValueEditors.Input(new UiValueInput(
                    "uiThemeScalar-" + GroupKey + "-" + EncKey,
                    Pair.Value.ToString("0.###", CultureInfo.InvariantCulture),
                    "editor.uitheme-scalar:" + GroupKey + ":" + EncKey + ":",
                    IsReadOnly,
                    "number")));
                Markup.Append("</div>");
                if (!IsReadOnly)
                {
                    Markup.Append(AssetEditorInstanceUtilities.BuildActionButton(
                        "uiThemeDelScalar-" + GroupKey + "-" + EncKey,
                        "\u00D7",
                        "editor.uitheme-del-scalar:" + GroupKey + ":" + EncKey,
                        true,
                        "ui-icon-btn-danger",
                        "Remove " + Pair.Key));
                }
                Markup.Append("</div>");
            }
        }
        Markup.Append("</div>");
        AssetEditorInstanceUtilities.AppendSectionCardEnd(Markup);
    }

    private void EditTheme(Func<UiThemeAsset, UiThemeAsset> Transform)
    {
        if (CurrentTheme is null)
        {
            return;
        }
        try
        {
            var Next = Transform(CurrentTheme);
            if (Document.Replace(Next.Serialize() + Environment.NewLine))
            {
                SyncFromDocument();
            }
        }
        catch (InvalidDataException Error)
        {
            Context.SetStatus(Error.Message);
        }
    }

    private void SyncFromDocument()
    {
        try
        {
            CurrentTheme = UiThemeAsset.Parse(Document.Source, Context.Path);
        }
        catch
        {
            CurrentTheme = null;
        }
        RebuildPreviewTree();
    }

    private void RebuildPreviewTree()
    {
        var Signature = CurrentTheme is null ? "invalid" : Document.Revision.ToString(CultureInfo.InvariantCulture);
        if (string.Equals(LastPreviewSignature, Signature, StringComparison.Ordinal))
        {
            return;
        }
        LastPreviewSignature = Signature;

        var Tokens = CurrentTheme?.ToThemeTokens() ?? UiThemeTokens.DefaultDark;
        CanvasHost.Theme = Tokens;

        var Scroll = new ScrollViewWidget
        {
            Id = "theme-preview-scroll",
            AllowVertical = true,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };
        var Stack = new VerticalStackWidget
        {
            Id = "theme-preview-stack",
            Gap = 14.0f,
            Padding = UiThickness.All(20.0f),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        Stack.AddChild(new TextWidget
        {
            Id = "theme-preview-heading",
            Text = CurrentTheme?.Name ?? "Invalid Theme",
            LocalStyle = new UiLocalStyleOverrides
            {
                FontRole = UiFontRole.Bold,
                FontSize = Tokens.ResolveFontSize("xl", 24.0f),
                TextColor = Tokens.ResolveColor("text.primary", UiColor.White),
            },
        });

        var SwatchRow = new HorizontalStackWidget
        {
            Id = "theme-preview-swatches",
            Gap = 10.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        var PreviewRadius = Tokens.ResolveRadius("md", 6.0f);
        var SwatchIndex = 0;
        foreach (var Pair in Tokens.Colors.OrderBy(P => P.Key, StringComparer.Ordinal).Take(8))
        {
            var Card = new PanelWidget
            {
                Id = "swatch-" + SwatchIndex,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(96.0f),
                    Height = UiAxisSize.Fixed(56.0f),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = Pair.Value,
                    BorderColor = Tokens.ResolveColor("border.default", UiColor.White),
                    BorderThickness = 1.0f,
                    CornerRadius = PreviewRadius,
                    Padding = UiThickness.All(6.0f),
                },
            };
            Card.AddChild(new TextWidget
            {
                Id = "swatch-label-" + SwatchIndex,
                Text = Pair.Key,
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = Tokens.ResolveFontSize("xs", 11.0f),
                    TextColor = Tokens.ResolveColor("text.primary", UiColor.White),
                },
            });
            SwatchRow.AddChild(Card);
            SwatchIndex++;
        }
        Stack.AddChild(SwatchRow);

        var ControlsRow = new HorizontalStackWidget
        {
            Id = "theme-preview-controls",
            Gap = 10.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        ControlsRow.AddChild(new ButtonWidget
        {
            Id = "theme-preview-button",
            Text = "Primary Action",
        });
        ControlsRow.AddChild(new TextInputWidget
        {
            Id = "theme-preview-input",
            Placeholder = "Sample Input",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(220.0f),
                Height = UiAxisSize.Fixed(32.0f),
            },
        });
        Stack.AddChild(ControlsRow);

        Scroll.AddChild(Stack);
        CanvasHost.Root = Scroll;
    }

    private static UiThemeAsset UpdateScalarGroup(UiThemeAsset Theme, string Group, string Key, float Value)
    {
        var FontSizes = new Dictionary<string, float>(Theme.FontSizes, StringComparer.Ordinal);
        var Radii = new Dictionary<string, float>(Theme.Radii, StringComparer.Ordinal);
        var Spacing = new Dictionary<string, float>(Theme.Spacing, StringComparer.Ordinal);
        if (string.Equals(Group, "fontSizes", StringComparison.Ordinal))
        {
            FontSizes[Key] = Value;
        }
        else if (string.Equals(Group, "radii", StringComparison.Ordinal))
        {
            Radii[Key] = Value;
        }
        else if (string.Equals(Group, "spacing", StringComparison.Ordinal))
        {
            Spacing[Key] = Value;
        }
        return UiThemeAsset.Create(Theme.Name, Theme.Colors, FontSizes, Radii, Spacing);
    }

    private static UiThemeAsset RemoveScalarKey(UiThemeAsset Theme, string Group, string Key)
    {
        var FontSizes = new Dictionary<string, float>(Theme.FontSizes, StringComparer.Ordinal);
        var Radii = new Dictionary<string, float>(Theme.Radii, StringComparer.Ordinal);
        var Spacing = new Dictionary<string, float>(Theme.Spacing, StringComparer.Ordinal);
        if (string.Equals(Group, "fontSizes", StringComparison.Ordinal))
        {
            FontSizes.Remove(Key);
        }
        else if (string.Equals(Group, "radii", StringComparison.Ordinal))
        {
            Radii.Remove(Key);
        }
        else if (string.Equals(Group, "spacing", StringComparison.Ordinal))
        {
            Spacing.Remove(Key);
        }
        return UiThemeAsset.Create(Theme.Name, Theme.Colors, FontSizes, Radii, Spacing);
    }

    private static string NextUniqueKey(IEnumerable<string> Existing, string Prefix)
    {
        var Set = Existing.ToHashSet(StringComparer.Ordinal);
        if (!Set.Contains(Prefix))
        {
            return Prefix;
        }
        var Index = 2;
        while (Set.Contains(Prefix + Index))
        {
            Index++;
        }
        return Prefix + Index;
    }

    private static IReadOnlyList<AssetDocumentDiagnostic> ValidateThemeSource(string Source)
    {
        var Result = new List<AssetDocumentDiagnostic>();
        try
        {
            var Theme = UiThemeAsset.Parse(Source, "ui-theme");
            if (Theme.Colors.Count == 0)
            {
                Result.Add(new AssetDocumentDiagnostic("warning", "SEUITHEME_EMPTY_COLORS", "Theme defines no color tokens"));
            }
        }
        catch (Exception Error)
        {
            Result.Add(new AssetDocumentDiagnostic("error", "SEUITHEME_INVALID", Error.Message));
        }
        return Result;
    }
}
