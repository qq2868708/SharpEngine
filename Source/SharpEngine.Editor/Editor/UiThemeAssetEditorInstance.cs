using System.Globalization;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Editor.Layout;
using SharpEngine.UI;

namespace SharpEngine.Editor;

internal sealed class UiThemeAssetEditorInstance : IAssetEditorInstance
{
    private static readonly UiColor SwatchBorderColor = new(106, 121, 142, 255);
    private static readonly UiColor ErrorBannerBackground = new(72, 32, 38, 255);
    private static readonly UiColor ErrorBannerBorder = new(186, 74, 86, 255);
    private static readonly UiColor ErrorBannerText = new(255, 214, 219, 255);

    private static readonly UiInteractiveStyle TokenInputStyle = new()
    {
        StyleId = "ui-theme.token-input",
        TargetKind = "TextInput",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.InputBackgroundColor),
            BorderColor = AssetEditorRetainedUi.InputBorderColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(28, 33, 41, 255)),
            BorderColor = new UiColor(78, 92, 112, 255),
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Focused = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(22, 26, 33, 255)),
            BorderColor = AssetEditorRetainedUi.AccentColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.DisabledInputBackgroundColor),
            BorderColor = AssetEditorRetainedUi.BorderColor,
            TextColor = AssetEditorRetainedUi.TextSecondaryColor,
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontRole = UiFontRole.Mono,
        FontSize = 11.5f,
        Padding = UiThickness.Symmetric(6.0f, 3.0f),
        TransitionSeconds = 0.05f,
    };

    private readonly EditorAssetOpenContext Context;
    private readonly TextAssetAuthoringDocument Document;
    private readonly string SlotId;
    private readonly UiHost CanvasHost;
    private readonly AssetEditorRetainedPaneSet RetainedPanes;
    private UiThemeAsset? CurrentTheme;
    private string LastPreviewSignature = string.Empty;

    public UiThemeAssetEditorInstance(EditorAssetOpenContext Context)
    {
        this.Context = Context;
        Document = new TextAssetAuthoringDocument(Context.Asset, Context.Path, ValidateThemeSource);
        SlotId = "ui-theme:" + Context.EditorRootId;
        CanvasHost = new UiHost(Context.EditorRootId, SlotId);
        CanvasHost.TexturePathResolver = UriOrPath => UiEditorHostBridge.ResolveTexturePath(Context.Runtime.Assets, UriOrPath);
        Context.Runtime.NativeCanvases.Register(SlotId, CanvasHost);

        RetainedPanes = new AssetEditorRetainedPaneSet(Context, "ui-theme", OnRetainedPaneInput);
        RetainedPanes.RegisterPane(
            "tokens",
            () => $"{Document.Revision}|{IsReadOnly}|{Asset.Id}",
            BuildTokensPaneRoot,
            360.0f,
            640.0f);
        RetainedPanes.RegisterPane(
            "diagnostics",
            () => $"{Document.Revision}|{Document.Diagnostics.Count}",
            Host =>
            {
                Host.Root = AssetEditorRetainedUi.BuildDiagnosticsViewRoot(Document.Diagnostics);
            },
            360.0f,
            320.0f);
        RetainedPanes.RegisterPane(
            "source",
            () => Document.Revision.ToString(CultureInfo.InvariantCulture),
            Host =>
            {
                Host.Root = AssetEditorRetainedUi.BuildSourceViewRoot(Document.Source);
            },
            360.0f,
            420.0f);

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

    public IReadOnlyList<AssetEditorPaneDefinition> Panes
    {
        get;
    } =
    [
        new("preview", "Preview", false),
        new("tokens", "Tokens"),
        new("diagnostics", "Diagnostics"),
        new("source", "Source"),
    ];

    public IReadOnlyList<AssetEditorCommandDefinition> Commands
    {
        get;
    } =
    [
        new("undo", "Undo", "Edit", 100, "reset", true),
        new("redo", "Redo", "Edit", 110, "reset", true),
        new("add-color", "Add Color Token", "Tokens", 200, "add", true),
        new("add-font-size", "Add Font Size", "Tokens", 210),
        new("add-radius", "Add Radius Token", "Tokens", 220),
        new("add-spacing", "Add Spacing Token", "Tokens", 230),
    ];

    internal UiHost? GetPaneUiHost(string PaneId)
    {
        if (string.Equals(PaneId, "preview", StringComparison.Ordinal))
        {
            return CanvasHost;
        }
        return RetainedPanes.GetHost(PaneId);
    }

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
            ApplyThemeName(Action[NamePrefix.Length..]);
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
                var Hex = Payload[(Sep + 1)..];
                ApplyColorToken(Key, Hex);
            }
            return true;
        }

        const string DelColorPrefix = "editor.uitheme-del-color:";
        if (Action.StartsWith(DelColorPrefix, StringComparison.Ordinal))
        {
            var Key = Uri.UnescapeDataString(Action[DelColorPrefix.Length..]);
            RemoveColorToken(Key);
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
                ApplyScalarToken(Group, Key, Parts[2]);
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
                RemoveScalarToken(Group, Key);
            }
            return true;
        }

        return false;
    }

    public string BuildPaneMarkup(string PaneId)
    {
        return PaneId switch
        {
            "preview" => BuildPreviewPane(),
            "tokens" or "diagnostics" or "source" => RetainedPanes.BuildViewportMarkup(PaneId),
            _ => string.Empty,
        };
    }

    public void Save()
    {
        Document.Save();
        SyncFromDocument();
    }

    public void Update(float DeltaSeconds)
    {
        UiEditorHostBridge.UpdateCanvasHost(Context, CanvasHost, "uiThemePreviewCanvas", DeltaSeconds, 960.0f, 640.0f);
        RetainedPanes.UpdateAll(DeltaSeconds);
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
        RetainedPanes.Dispose();
        Context.Runtime.NativeCanvases.Unregister(SlotId);
    }

    private string BuildPreviewPane()
    {
        return "<div class=\"viewport3d\"><viewport id=\"uiThemePreviewCanvas\" data-native-ui-canvas=\"" +
            AssetEditorInstanceUtilities.EscapeAttribute(SlotId) +
            "\" tabindex=\"0\" /></div>";
    }

    private void OnRetainedPaneInput()
    {
        RebuildPreviewTree();
    }

    private void ApplyThemeName(string RawName)
    {
        if (IsReadOnly || CurrentTheme is null)
        {
            return;
        }
        var NextName = RawName.Trim();
        if (!string.IsNullOrWhiteSpace(NextName))
        {
            EditTheme(Theme => UiThemeAsset.Create(NextName, Theme.Colors, Theme.FontSizes, Theme.Radii, Theme.Spacing));
        }
    }

    private void ApplyColorToken(string Key, string RawHex)
    {
        if (IsReadOnly || CurrentTheme is null)
        {
            return;
        }
        var Hex = RawHex.Trim();
        EditTheme(Theme =>
        {
            var Colors = new Dictionary<string, string>(Theme.Colors, StringComparer.Ordinal);
            Colors[Key] = Hex;
            return UiThemeAsset.Create(Theme.Name, Colors, Theme.FontSizes, Theme.Radii, Theme.Spacing);
        });
    }

    private void RemoveColorToken(string Key)
    {
        if (IsReadOnly || CurrentTheme is null)
        {
            return;
        }
        EditTheme(Theme =>
        {
            var Colors = new Dictionary<string, string>(Theme.Colors, StringComparer.Ordinal);
            Colors.Remove(Key);
            return UiThemeAsset.Create(Theme.Name, Colors, Theme.FontSizes, Theme.Radii, Theme.Spacing);
        });
    }

    private void ApplyScalarToken(string Group, string Key, string RawValue)
    {
        if (IsReadOnly || CurrentTheme is null)
        {
            return;
        }
        float Parsed;
        if (float.TryParse(RawValue.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out Parsed) && float.IsFinite(Parsed))
        {
            EditTheme(Theme => UpdateScalarGroup(Theme, Group, Key, Parsed));
        }
    }

    private void RemoveScalarToken(string Group, string Key)
    {
        if (IsReadOnly || CurrentTheme is null)
        {
            return;
        }
        EditTheme(Theme => RemoveScalarKey(Theme, Group, Key));
    }

    private void BuildTokensPaneRoot(UiHost Host)
    {
        var ScrollRoot = AssetEditorRetainedUi.CreateScrollRoot("uiThemeTokensScroll");
        var Content = ScrollRoot.Content;

        if (CurrentTheme is null)
        {
            var ErrorBanner = new PanelWidget
            {
                Id = "uiThemeParseError",
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = ErrorBannerBackground,
                    BorderColor = ErrorBannerBorder,
                    BorderThickness = 1.0f,
                    CornerRadius = 4.0f,
                    Padding = UiThickness.Symmetric(10.0f, 8.0f),
                },
            };
            ErrorBanner.AddChild(new TextWidget
            {
                Id = "uiThemeParseErrorText",
                Text = "Theme JSON has syntax or schema errors. See Diagnostics.",
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 12.0f,
                    TextColor = ErrorBannerText,
                    TextOverflow = UiTextOverflow.Wrap,
                },
            });
            Content.AddChild(ErrorBanner);
            Host.Root = ScrollRoot.Scroll;
            return;
        }

        var IdentitySection = AssetEditorRetainedUi.CreateSectionCard("Identity");
        IdentitySection.Body.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow("Asset ID", Asset.Id));
        IdentitySection.Body.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Theme Name",
            CurrentTheme.Name,
            IsReadOnly,
            ApplyThemeName,
            InputId: "uiThemeNameInput",
            ActionName: "editor.uitheme-name:"));
        Content.AddChild(IdentitySection.Card);

        ButtonWidget? AddColorButton = null;
        if (!IsReadOnly)
        {
            AddColorButton = AssetEditorRetainedUi.CreateButton(
                "uiThemeAddColor",
                "+ Add",
                () => ExecuteCommand("add-color"),
                Enabled: true,
                Accent: true,
                ActionName: "editor.asset-command:add-color",
                Height: 22.0f);
        }
        var ColorsSection = AssetEditorRetainedUi.CreateSectionCard(
            "Colors",
            CurrentTheme.Colors.Count.ToString(CultureInfo.InvariantCulture),
            AddColorButton);
        if (CurrentTheme.Colors.Count == 0)
        {
            ColorsSection.Body.AddChild(CreateEmptySectionText("No color tokens defined."));
        }
        else
        {
            foreach (var Pair in CurrentTheme.Colors.OrderBy(Entry => Entry.Key, StringComparer.Ordinal))
            {
                var TokenKey = Pair.Key;
                var EncKey = Uri.EscapeDataString(TokenKey);
                var ParsedColor = UiColor.Parse(Pair.Value, UiColor.White);

                var Row = new HorizontalStackWidget
                {
                    Gap = 6.0f,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Auto,
                    },
                };

                var Swatch = new PanelWidget
                {
                    Id = "uiThemeSwatch-" + EncKey,
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fixed(18.0f),
                        Height = UiAxisSize.Fixed(18.0f),
                        VerticalAlignment = UiAlignment.Center,
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        BackgroundColor = ParsedColor,
                        BorderColor = SwatchBorderColor,
                        BorderThickness = 1.0f,
                        CornerRadius = 3.0f,
                        Padding = UiThickness.Zero,
                    },
                };
                Row.AddChild(Swatch);

                Row.AddChild(CreateTokenLabel(TokenKey, 0.45f));

                var ColorInputId = "uiThemeColor-" + EncKey;
                var ColorInput = CreateTokenInput(
                    ColorInputId,
                    Pair.Value,
                    IsReadOnly ? string.Empty : "editor.uitheme-color:" + EncKey + ":",
                    0.55f,
                    true);
                if (!IsReadOnly)
                {
                    ColorInput.TextCommitted += NextValue => ApplyColorToken(TokenKey, NextValue);
                }
                Row.AddChild(ColorInput);

                if (!IsReadOnly)
                {
                    Row.AddChild(CreateDeleteTokenButton(
                        "uiThemeDelColor-" + EncKey,
                        "editor.uitheme-del-color:" + EncKey,
                        "Remove " + TokenKey,
                        () => RemoveColorToken(TokenKey)));
                }

                ColorsSection.Body.AddChild(Row);
            }
        }
        Content.AddChild(ColorsSection.Card);

        AppendScalarGroup(Content, "Font Sizes", "fontSizes", CurrentTheme.FontSizes, "uiThemeAddFontSize", "add-font-size");
        AppendScalarGroup(Content, "Corner Radii", "radii", CurrentTheme.Radii, "uiThemeAddRadius", "add-radius");
        AppendScalarGroup(Content, "Spacing", "spacing", CurrentTheme.Spacing, "uiThemeAddSpacing", "add-spacing");

        Host.Root = ScrollRoot.Scroll;
    }

    private void AppendScalarGroup(
        VerticalStackWidget Content,
        string TitleLabel,
        string GroupKey,
        IReadOnlyDictionary<string, float> Values,
        string AddButtonId,
        string AddCommandId)
    {
        ButtonWidget? AddButton = null;
        if (!IsReadOnly)
        {
            AddButton = AssetEditorRetainedUi.CreateButton(
                AddButtonId,
                "+ Add",
                () => ExecuteCommand(AddCommandId),
                Enabled: true,
                Accent: true,
                ActionName: "editor.asset-command:" + AddCommandId,
                Height: 22.0f);
        }
        var Section = AssetEditorRetainedUi.CreateSectionCard(
            TitleLabel,
            Values.Count.ToString(CultureInfo.InvariantCulture),
            AddButton);

        if (Values.Count == 0)
        {
            Section.Body.AddChild(CreateEmptySectionText("No tokens defined."));
        }
        else
        {
            foreach (var Pair in Values.OrderBy(Entry => Entry.Key, StringComparer.Ordinal))
            {
                var TokenKey = Pair.Key;
                var EncKey = Uri.EscapeDataString(TokenKey);

                var Row = new HorizontalStackWidget
                {
                    Gap = 6.0f,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Auto,
                    },
                };

                Row.AddChild(CreateTokenLabel(TokenKey, 0.55f));

                var ScalarInputId = "uiThemeScalar-" + GroupKey + "-" + EncKey;
                var ScalarInput = CreateTokenInput(
                    ScalarInputId,
                    Pair.Value.ToString("0.###", CultureInfo.InvariantCulture),
                    IsReadOnly ? string.Empty : "editor.uitheme-scalar:" + GroupKey + ":" + EncKey + ":",
                    0.45f,
                    true);
                if (!IsReadOnly)
                {
                    ScalarInput.TextCommitted += NextValue => ApplyScalarToken(GroupKey, TokenKey, NextValue);
                }
                Row.AddChild(ScalarInput);

                if (!IsReadOnly)
                {
                    Row.AddChild(CreateDeleteTokenButton(
                        "uiThemeDelScalar-" + GroupKey + "-" + EncKey,
                        "editor.uitheme-del-scalar:" + GroupKey + ":" + EncKey,
                        "Remove " + TokenKey,
                        () => RemoveScalarToken(GroupKey, TokenKey)));
                }

                Section.Body.AddChild(Row);
            }
        }

        Content.AddChild(Section.Card);
    }

    private TextWidget CreateTokenLabel(string TokenKey, float FillWeight)
    {
        return new TextWidget
        {
            Text = TokenKey,
            Tooltip = TokenKey,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(FillWeight),
                Height = UiAxisSize.Fixed(24.0f),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.5f,
                TextColor = AssetEditorRetainedUi.TextSecondaryColor,
                TextOverflow = UiTextOverflow.Ellipsis,
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        };
    }

    private TextInputWidget CreateTokenInput(
        string InputId,
        string ValueText,
        string ActionName,
        float FillWeight,
        bool Monospace)
    {
        return new TextInputWidget
        {
            Id = InputId,
            SemanticId = InputId,
            Value = ValueText,
            ReadOnly = IsReadOnly,
            Enabled = !IsReadOnly,
            Focusable = !IsReadOnly,
            KeepFocusOnSubmit = false,
            ActionName = IsReadOnly ? string.Empty : ActionName,
            Style = TokenInputStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(FillWeight),
                Height = UiAxisSize.Fixed(24.0f),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontRole = Monospace ? UiFontRole.Mono : UiFontRole.Regular,
            },
        };
    }

    private static ButtonWidget CreateDeleteTokenButton(
        string ButtonId,
        string ActionName,
        string TooltipText,
        Action OnClick)
    {
        var DeleteButton = AssetEditorRetainedUi.CreateButton(
            ButtonId,
            "\u00D7",
            OnClick,
            Enabled: true,
            Danger: true,
            ActionName: ActionName,
            Height: 24.0f);
        DeleteButton.Tooltip = TooltipText;
        DeleteButton.Slot = new UiLayoutSlot
        {
            Width = UiAxisSize.Fixed(24.0f),
            Height = UiAxisSize.Fixed(24.0f),
            VerticalAlignment = UiAlignment.Center,
        };
        DeleteButton.LocalStyle = DeleteButton.LocalStyle with
        {
            Padding = UiThickness.Zero,
        };
        return DeleteButton;
    }

    private static TextWidget CreateEmptySectionText(string Message)
    {
        return new TextWidget
        {
            Text = Message,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.5f,
                TextColor = AssetEditorRetainedUi.TextMutedColor,
                TextOverflow = UiTextOverflow.Wrap,
            },
        };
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
        RetainedPanes.SyncAll();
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
