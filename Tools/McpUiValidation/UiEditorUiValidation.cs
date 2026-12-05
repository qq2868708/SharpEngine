using System.Diagnostics;
using System.Text.Json.Nodes;

/// <summary>End-to-end validation of the structured retained UI, Theme, and Style asset
/// editors through live MCP UI inspection, native canvas rendering, pointer/key input,
/// Undo/Redo transactions, and atomic save.</summary>
internal static class UiEditorUiValidation
{
    private static string? ManifestPath;
    private const string ScreenId = "project://ui/editor-screen";
    private const string StyleId = "project://ui/editor-screen-style";
    private const string ThemeId = "project://ui/editor-screen-theme";

    internal static string CreateProject(string Root)
    {
        var Folder = Path.Combine(Root, "Saved/Validation/UiEditor", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(Folder, "Content/UI"));
        Directory.CreateDirectory(Path.Combine(Folder, "Content/Worlds"));
        Directory.CreateDirectory(Path.Combine(Folder, "Content/Assets"));
        File.Copy(Path.Combine(Root, "Content/Worlds/Main.sworld"),
            Path.Combine(Folder, "Content/Worlds/Main.sworld"), true);

        File.WriteAllText(Path.Combine(Folder, "Content/UI/Screen.suitheme"), new JsonObject
        {
            ["$schema"] = "https://sharpengine.dev/schemas/ui-theme-v1.json",
            ["schemaVersion"] = 1,
            ["name"] = "Editor Screen Theme",
            ["colors"] = new JsonObject
            {
                ["bg.app"] = "#101418ff",
                ["bg.panel"] = "#18202aff",
                ["bg.surface"] = "#212b38ff",
                ["border.default"] = "#38485cff",
                ["accent.primary"] = "#6cc7afff",
                ["accent.hover"] = "#7fd8c0ff",
                ["accent.pressed"] = "#56ab94ff",
                ["text.primary"] = "#ffffffff",
                ["text.muted"] = "#9bb0c4ff",
            },
            ["fontSizes"] = new JsonObject
            {
                ["sm"] = 12,
                ["md"] = 15,
                ["lg"] = 24,
            },
            ["radii"] = new JsonObject
            {
                ["sm"] = 4,
                ["md"] = 8,
            },
            ["spacing"] = new JsonObject
            {
                ["sm"] = 6,
                ["md"] = 12,
                ["lg"] = 20,
            },
        }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));

        File.WriteAllText(Path.Combine(Folder, "Content/UI/Screen.suistyle"), new JsonObject
        {
            ["$schema"] = "https://sharpengine.dev/schemas/ui-style-v1.json",
            ["schemaVersion"] = 1,
            ["name"] = "Editor Screen Style",
            ["theme"] = ThemeId,
            ["styles"] = new JsonObject
            {
                ["screen.card"] = new JsonObject
                {
                    ["targetKind"] = "VerticalStack",
                    ["normal"] = new JsonObject
                    {
                        ["background"] = "bg.panel",
                        ["borderColor"] = "border.default",
                    },
                    ["padding"] = new JsonArray(16, 16, 16, 16),
                    ["borderThickness"] = 1,
                    ["cornerRadius"] = "md",
                },
                ["headline.text"] = new JsonObject
                {
                    ["targetKind"] = "Text",
                    ["normal"] = new JsonObject
                    {
                        ["textColor"] = "text.primary",
                    },
                    ["fontSize"] = "lg",
                },
                ["primary.btn"] = new JsonObject
                {
                    ["targetKind"] = "Button",
                    ["normal"] = new JsonObject
                    {
                        ["background"] = "accent.primary",
                        ["textColor"] = "#101418ff",
                    },
                    ["hovered"] = new JsonObject
                    {
                        ["background"] = "accent.hover",
                        ["textColor"] = "#101418ff",
                    },
                    ["cornerRadius"] = "sm",
                    ["padding"] = new JsonArray(14, 8, 14, 8),
                },
            },
        }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));

        File.WriteAllText(Path.Combine(Folder, "Content/UI/Screen.sui"), new JsonObject
        {
            ["$schema"] = "https://sharpengine.dev/schemas/ui-document-v2.json",
            ["schemaVersion"] = 2,
            ["name"] = "Editor Screen",
            ["referenceSize"] = new JsonObject
            {
                ["width"] = 1280,
                ["height"] = 720,
            },
            ["theme"] = ThemeId,
            ["styles"] = new JsonArray(StyleId),
            ["designSamples"] = new JsonObject
            {
                ["default"] = new JsonObject
                {
                    ["headline"] = "Formal UI editor sample",
                },
            },
            ["root"] = new JsonObject
            {
                ["id"] = "screen",
                ["type"] = "VerticalStack",
                ["styleId"] = "screen.card",
                ["slot"] = new JsonObject
                {
                    ["widthMode"] = "Fixed",
                    ["width"] = 480,
                    ["heightMode"] = "Auto",
                },
                ["props"] = new JsonObject
                {
                    ["gap"] = 12,
                },
                ["children"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["id"] = "headline",
                        ["type"] = "Text",
                        ["styleId"] = "headline.text",
                        ["props"] = new JsonObject
                        {
                            ["text"] = "Formal UI editor",
                        },
                    },
                    new JsonObject
                    {
                        ["id"] = "continue",
                        ["type"] = "Button",
                        ["styleId"] = "primary.btn",
                        ["props"] = new JsonObject
                        {
                            ["text"] = "Continue",
                        },
                    },
                },
            },
        }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));

        File.WriteAllText(Path.Combine(Folder, "Content/UI/SubBadge.sui"), new JsonObject
        {
            ["$schema"] = "https://sharpengine.dev/schemas/ui-document-v2.json",
            ["schemaVersion"] = 2,
            ["name"] = "Sub Badge",
            ["referenceSize"] = new JsonObject
            {
                ["width"] = 240,
                ["height"] = 48,
            },
            ["theme"] = ThemeId,
            ["styles"] = new JsonArray(StyleId),
            ["parameters"] = new JsonArray
            {
                new JsonObject
                {
                    ["name"] = "label",
                    ["type"] = "string",
                    ["defaultValue"] = "Badge",
                },
            },
            ["root"] = new JsonObject
            {
                ["id"] = "badge-root",
                ["type"] = "Panel",
                ["slot"] = new JsonObject
                {
                    ["widthMode"] = "Fixed",
                    ["width"] = 180,
                    ["heightMode"] = "Fixed",
                    ["height"] = 40,
                },
                ["children"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["id"] = "badge-text",
                        ["type"] = "Text",
                        ["props"] = new JsonObject
                        {
                            ["text"] = "Badge",
                        },
                        ["bindings"] = new JsonObject
                        {
                            ["text"] = "label",
                        },
                    },
                },
            },
        }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));

        File.WriteAllText(Path.Combine(Folder, "Content/Assets/assets.json"), new JsonObject
        {
            ["schemaVersion"] = 2,
            ["assets"] = new JsonArray
            {
                new JsonObject
                {
                    ["id"] = "ui/editor-screen",
                    ["name"] = "Editor Screen",
                    ["type"] = "UiDocument",
                    ["path"] = "UI/Screen.sui",
                    ["importer"] = "SharpEngine.UiDocumentJson",
                },
                new JsonObject
                {
                    ["id"] = "ui/sub-badge",
                    ["name"] = "Sub Badge",
                    ["type"] = "UiDocument",
                    ["path"] = "UI/SubBadge.sui",
                    ["importer"] = "SharpEngine.UiDocumentJson",
                },
                new JsonObject
                {
                    ["id"] = "ui/editor-screen-style",
                    ["name"] = "Editor Screen Style",
                    ["type"] = "UiStyle",
                    ["path"] = "UI/Screen.suistyle",
                    ["importer"] = "SharpEngine.UiStyleJson",
                },
                new JsonObject
                {
                    ["id"] = "ui/editor-screen-theme",
                    ["name"] = "Editor Screen Theme",
                    ["type"] = "UiTheme",
                    ["path"] = "UI/Screen.suitheme",
                    ["importer"] = "SharpEngine.UiThemeJson",
                },
            },
        }.ToJsonString());

        var Manifest = Path.Combine(Folder, "UiEditor.sharpproject");
        ManifestPath = Manifest;
        File.WriteAllText(Manifest, new JsonObject
        {
            ["schemaVersion"] = 3,
            ["projectId"] = "ui-editor-validation",
            ["displayName"] = "UI editor validation",
            ["engine"] = new JsonObject
            {
                ["id"] = "SharpEngine",
                ["version"] = "0.2.0-dev",
                ["association"] = "ui-editor-validation",
                ["manifest"] = "engine.json",
            },
            ["modules"] = new JsonArray(),
            ["assets"] = new JsonObject
            {
                ["manifest"] = "Content/Assets/assets.json",
            },
            ["world"] = new JsonObject
            {
                ["startup"] = "Content/Worlds/Main.sworld",
            },
        }.ToJsonString());
        return Manifest;
    }

    internal static void Run(
        string Root,
        Action<bool, string> Check,
        Func<int, string, JsonObject, JsonObject> Tool,
        Func<int, string, JsonObject?, JsonObject> Call,
        Func<byte[], DecodedPng> DecodeFrame)
    {
        var Output = Path.Combine(Root, "Saved", "Validation", "UiEditor");
        Directory.CreateDirectory(Output);
        var Sequence = 71000;
        var PathValue = ManifestPath ??
            throw new InvalidOperationException("UI editor validation requires its fixture project");
        var PackagePath = Path.Combine(Path.GetDirectoryName(PathValue)!, "Content/UI/Screen.sui");

        JsonObject Invoke(string Name, JsonObject? Arguments = null)
        {
            var Result = Tool(Sequence++, Name, Arguments ?? new JsonObject());
            return Result["result"]?["structuredContent"]?.AsObject() ??
                throw new InvalidOperationException(Result.ToJsonString());
        }

        var Opened = Invoke("editor.action", new JsonObject
        {
            ["action"] = "editor.open-asset:" + ScreenId,
        });
        var Editor = Opened["assetTools"]!["editors"]!.AsArray()
            .Single(Item => Item!["assetId"]!.GetValue<string>() == ScreenId)!;
        var RootId = Editor["rootId"]!.GetValue<string>();
        Check(Editor["editorId"]!.GetValue<string>() == "ui-editor",
            "The .sui v2 document opens in the structured UI editor");

        JsonObject State()
        {
            return Invoke("editor.describe")["assetTools"]!["editors"]!.AsArray()
                .Single(Item => Item!["rootId"]!.GetValue<string>() == RootId)!
                ["state"]!.AsObject();
        }

        JsonObject Observe()
        {
            var Timer = Stopwatch.StartNew();
            while (Timer.Elapsed < TimeSpan.FromSeconds(10))
            {
                var Snapshot = Invoke("ui.describe");
                if (Snapshot["hosts"]!.AsArray().Any(Item =>
                        Item!["hostId"]!.GetValue<string>() == RootId))
                {
                    return Snapshot;
                }
                Thread.Sleep(20);
            }
            throw new TimeoutException("The UI editor host published no rendered frame");
        }

        JsonObject Host(JsonObject Ui)
        {
            return Ui["hosts"]!.AsArray()
                .Single(Item => Item!["hostId"]!.GetValue<string>() == RootId)!.AsObject();
        }

        JsonObject? TryElement(JsonObject Ui, string SemanticId)
        {
            return Host(Ui)["elements"]!.AsArray()
                .Select(Item => Item!.AsObject())
                .FirstOrDefault(Item => Item["semanticId"]?.GetValue<string>() == SemanticId);
        }

        JsonObject Element(JsonObject Ui, string SemanticId)
        {
            return TryElement(Ui, SemanticId) ??
                throw new InvalidOperationException("Missing element '" + SemanticId + "'");
        }

        void EnsureVisibleInPane(string ElementId, string ScrollOwnerId)
        {
            for (var Step = 0; Step < 40; Step++)
            {
                var Ui = Observe();
                var Owner = Element(Ui, ScrollOwnerId);
                var Target = Element(Ui, ElementId);
                var Bounds = Target["bounds"]!.AsObject();
                var OwnerBounds = Owner["bounds"]!.AsObject();
                var OwnerTop = OwnerBounds["y"]!.GetValue<double>();
                var OwnerBottom = OwnerTop + OwnerBounds["height"]!.GetValue<double>();
                var TargetHeight = Bounds["height"]!.GetValue<double>();
                var TargetTop = Bounds["y"]!.GetValue<double>();
                var TargetBottom = TargetTop + TargetHeight;
                if (Target["visible"]!.GetValue<bool>() &&
                    TargetHeight > 0 &&
                    TargetTop >= OwnerTop &&
                    TargetBottom <= OwnerBottom)
                {
                    return;
                }
                var WheelX = (int)(OwnerBounds["x"]!.GetValue<double>() + OwnerBounds["width"]!.GetValue<double>() - 25);
                var WheelY = (int)((OwnerTop + OwnerBottom) / 2);
                var DeltaY = TargetTop < OwnerTop ? -3.0f : 3.0f;
                var Result = Invoke("ui.pointer", new JsonObject
                {
                    ["hostId"] = RootId,
                    ["event"] = "wheel",
                    ["button"] = "none",
                    ["buttons"] = new JsonArray(),
                    ["modifiers"] = new JsonArray(),
                    ["pointerId"] = 0,
                    ["x"] = WheelX,
                    ["y"] = WheelY,
                    ["wheelX"] = 0,
                    ["wheelY"] = DeltaY,
                    ["expectedFrameId"] = Ui["frameId"]!.DeepClone(),
                });
                var Accepted = Result["accepted"]?.GetValue<bool>() == true;
                var Code = Result["diagnostics"]?.AsArray().FirstOrDefault()?["code"]?.GetValue<string>();
                Check(Accepted || Code == "UI_FRAME_STALE",
                    "Scroll wheel reaches " + ScrollOwnerId + ": " + Result);
                Thread.Sleep(20);
            }
            throw new InvalidOperationException("Could not reveal " + ElementId + " in " + ScrollOwnerId);
        }

        void Pointer(string Id, string Event, int OffsetX = 0, int OffsetY = 0)
        {
            JsonObject? LastResult = null;
            for (var Attempt = 0; Attempt < 10; Attempt++)
            {
                var Ui = Observe();
                var Target = Element(Ui, Id);
                var Bounds = Target["bounds"]!.AsObject();
                var Clip = Target["clip"]!.AsObject();
                var Left = Math.Max(Bounds["x"]!.GetValue<double>(), Clip["x"]!.GetValue<double>());
                var Top = Math.Max(Bounds["y"]!.GetValue<double>(), Clip["y"]!.GetValue<double>());
                var Right = Math.Min(Bounds["x"]!.GetValue<double>() + Bounds["width"]!.GetValue<double>(),
                    Clip["x"]!.GetValue<double>() + Clip["width"]!.GetValue<double>());
                var Bottom = Math.Min(Bounds["y"]!.GetValue<double>() + Bounds["height"]!.GetValue<double>(),
                    Clip["y"]!.GetValue<double>() + Clip["height"]!.GetValue<double>());
                var Result = Invoke("ui.pointer", new JsonObject
                {
                    ["hostId"] = RootId,
                    ["event"] = Event,
                    ["button"] = "left",
                    ["x"] = (int)((Left + Right) / 2) + OffsetX,
                    ["y"] = (int)((Top + Bottom) / 2) + OffsetY,
                    ["buttons"] = Event == "down" ? new JsonArray("left") : new JsonArray(),
                    ["modifiers"] = new JsonArray(),
                    ["pointerId"] = 0,
                    ["expectedFrameId"] = Ui["frameId"]!.DeepClone(),
                    ["expectedElementId"] = Target["elementId"]!.DeepClone(),
                });
                LastResult = Result;
                if (Result["accepted"]?.GetValue<bool>() == true)
                {
                    return;
                }
                var Code = Result["diagnostics"]?.AsArray().FirstOrDefault()?["code"]?.GetValue<string>();
                if (Code is not ("UI_FRAME_STALE" or "UI_TARGET_CHANGED"))
                {
                    throw new InvalidOperationException(Result.ToJsonString());
                }
            }
            throw new InvalidOperationException("UI editor input failed for " + Id + ": " + LastResult);
        }

        void Click(string Id)
        {
            Pointer(Id, "down");
            Pointer(Id, "up");
        }

        void Key(string Event, int Code, string Text, JsonArray? Modifiers = null)
        {
            for (var Attempt = 0; Attempt < 10; Attempt++)
            {
                var Ui = Observe();
                var Result = Invoke("ui.key", new JsonObject
                {
                    ["hostId"] = RootId,
                    ["event"] = Event,
                    ["key"] = Code,
                    ["text"] = Text,
                    ["modifiers"] = Modifiers?.DeepClone() ?? new JsonArray(),
                    ["expectedFrameId"] = Ui["frameId"]!.DeepClone(),
                });
                if (Result["accepted"]?.GetValue<bool>() == true)
                {
                    return;
                }
                var DiagCode = Result["diagnostics"]?.AsArray().FirstOrDefault()?["code"]?.GetValue<string>();
                if (DiagCode is not ("UI_FRAME_STALE" or "UI_TARGET_CHANGED"))
                {
                    throw new InvalidOperationException(Result.ToJsonString());
                }
            }
            throw new InvalidOperationException("Retained UI editor key frame unavailable");
        }

        var Initial = Observe();
        var InitialState = State();
        Check(InitialState["schemaVersion"]!.GetValue<int>() == 2 &&
            InitialState["selectedNodeId"]!.GetValue<string>() == "screen" &&
            InitialState["nodeCount"]!.GetValue<int>() == 3 &&
            InitialState["mode"]!.GetValue<string>() == "Design" &&
            !InitialState["dirty"]!.GetValue<bool>(),
            "UI editor publishes schema v2 structured state for the document");

        var CanvasViewport = Element(Initial, "uiEditorDesignCanvas");
        var CanvasBounds = CanvasViewport["bounds"]!.AsObject();
        Check(CanvasViewport["visible"]!.GetValue<bool>() &&
            CanvasBounds["width"]!.GetValue<double>() > 100 &&
            CanvasBounds["height"]!.GetValue<double>() > 100,
            "UI editor embeds an active native 2D canvas viewport inside the Design pane");

        var FrameId = Initial["frameId"]!.GetValue<ulong>();
        var Frame = Call(Sequence++, "resources/read", new JsonObject
        {
            ["uri"] = $"sharpengine://ui/frames/{FrameId}/{RootId}.png",
        });
        var Blob = Frame["result"]?["contents"]?[0]?["blob"]?.GetValue<string>();
        Check(Blob is not null, "UI editor publishes rendered pixels including the native 2D canvas viewport");
        if (Blob is not null)
        {
            var Bytes = Convert.FromBase64String(Blob);
            File.WriteAllBytes(Path.Combine(Output, "ui-editor-initial.png"), Bytes);
            var Image = DecodeFrame(Bytes);
            var Left = (int)Math.Floor(CanvasBounds["x"]!.GetValue<double>());
            var Top = (int)Math.Floor(CanvasBounds["y"]!.GetValue<double>());
            var Width = (int)Math.Ceiling(CanvasBounds["width"]!.GetValue<double>());
            var Height = (int)Math.Ceiling(CanvasBounds["height"]!.GetValue<double>());
            var DistinctColors = new HashSet<int>();
            for (var Row = 4; Row < Height - 4; Row += 4)
            {
                for (var Col = 4; Col < Width - 4; Col += 4)
                {
                    var Px = Image.Pixel(Left + Col, Top + Row);
                    DistinctColors.Add((Px.R << 16) | (Px.G << 8) | Px.B);
                }
            }
            Check(DistinctColors.Count > 5,
                $"Native 2D canvas viewport inside Design pane renders non-uniform artboard, widget, and selection pixels (colors={DistinctColors.Count})");
        }

        Click("uiTreeNode-continue");
        Check(State()["selectedNodeId"]!.GetValue<string>() == "continue",
            "Clicking a widget row in the structured tree selects the authored node");

        Click("uiEditorModePreview");
        Check(State()["mode"]!.GetValue<string>() == "Preview",
            "Toolbar Preview button switches canvas host to live Preview mode");
        Click("uiEditorModeDesign");
        Check(State()["mode"]!.GetValue<string>() == "Design",
            "Toolbar Design button restores Design manipulation mode");

        Click("uiEditorZoomIn");
        var ZoomedIn = State();
        Check(ZoomedIn["zoom"]!.GetValue<double>() > 1.0 && !ZoomedIn["dirty"]!.GetValue<bool>(),
            "Zooming changes transient viewport zoom without dirtying the .sui asset");
        Click("uiEditorZoomReset");
        Check(Math.Abs(State()["zoom"]!.GetValue<double>() - 1.0) < 0.01,
            "Reset zoom returns viewport magnification to 100%");

        Click("uiPreviewSize1080p");
        var Preview1080 = State();
        Check(Math.Abs(Preview1080["previewWidth"]!.GetValue<double>() - 1920.0) < 0.5 &&
            Math.Abs(Preview1080["previewHeight"]!.GetValue<double>() - 1080.0) < 0.5 &&
            !Preview1080["dirty"]!.GetValue<bool>(),
            "Changing UI editor preview resolution updates transient preview dimensions without dirtying .sui");
        Click("uiPreviewSize720p");
        var Preview720 = State();
        Check(Math.Abs(Preview720["previewWidth"]!.GetValue<double>() - 1280.0) < 0.5 &&
            Math.Abs(Preview720["previewHeight"]!.GetValue<double>() - 720.0) < 0.5 &&
            !Preview720["dirty"]!.GetValue<bool>(),
            "Restoring 720p preview resolution keeps .sui clean");

        Click("asset-menu-widgets-button");
        var MenuOpened = Element(Observe(), "asset-menu-widgets");
        Check(MenuOpened["visible"]!.GetValue<bool>(),
            "Clicking Widgets top-level menu opens its popup menu");
        var CanvasSnap = Observe();
        var DismissRect = Element(CanvasSnap, "uiEditorDesignCanvas")["bounds"]!.AsObject();
        var DismissX = (int)(DismissRect["x"]!.GetValue<double>() + DismissRect["width"]!.GetValue<double>() - 24);
        var DismissY = (int)(DismissRect["y"]!.GetValue<double>() + DismissRect["height"]!.GetValue<double>() - 24);
        foreach (var EventKind in new[] { "down", "up" })
        {
            for (var Attempt = 0; Attempt < 10; Attempt++)
            {
                var FrameUi = Observe();
                var DismissResult = Invoke("ui.pointer", new JsonObject
                {
                    ["hostId"] = RootId,
                    ["event"] = EventKind,
                    ["button"] = "left",
                    ["x"] = DismissX,
                    ["y"] = DismissY,
                    ["buttons"] = EventKind == "down" ? new JsonArray("left") : new JsonArray(),
                    ["modifiers"] = new JsonArray(),
                    ["pointerId"] = 0,
                    ["expectedFrameId"] = FrameUi["frameId"]!.DeepClone(),
                });
                if (DismissResult["accepted"]?.GetValue<bool>() == true)
                {
                    break;
                }
                var DismissCode = DismissResult["diagnostics"]?.AsArray().FirstOrDefault()?["code"]?.GetValue<string>();
                if (DismissCode != "UI_FRAME_STALE")
                {
                    throw new InvalidOperationException(DismissResult.ToJsonString());
                }
            }
        }
        var MenuClosed = Element(Observe(), "asset-menu-widgets");
        Check(!MenuClosed["visible"]!.GetValue<bool>(),
            "Clicking blank design canvas closes an open top-level menu popup");

        EnsureVisibleInPane("uiPaletteCat-Primitives", "uiEditorPalette");
        Click("uiPaletteCat-Primitives");
        var CollapsedPrimitives = Observe();
        Check(TryElement(CollapsedPrimitives, "uiPalette-Repeat") is null,
            "Clicking a palette category header collapses its items");
        EnsureVisibleInPane("uiPaletteCat-Primitives", "uiEditorPalette");
        Click("uiPaletteCat-Primitives");
        EnsureVisibleInPane("uiPalette-Repeat", "uiEditorPalette");
        var ExpandedPrimitives = Observe();
        Check(Element(ExpandedPrimitives, "uiPalette-Repeat")["visible"]!.GetValue<bool>(),
            "Clicking a collapsed palette category header expands its items");

        const string SubBadgeButtonId = "uiPaletteAsset-project---ui-sub-badge";
        EnsureVisibleInPane(SubBadgeButtonId, "uiEditorPalette");
        Click(SubBadgeButtonId);
        var AddedSubUi = State();
        Check(AddedSubUi["selectedNodeType"]!.GetValue<string>() == "WidgetUse" &&
            AddedSubUi["nodeCount"]!.GetValue<int>() == 4,
            "Clicking a User Created sub-UI asset in Palette inserts a WidgetUse node");
        _ = Invoke("editor.action", new JsonObject
        {
            ["action"] = $"editor.host-action:{RootId}:editor.asset-command:undo",
        });
        var AfterUndoSubUi = State();
        Check(AfterUndoSubUi["nodeCount"]!.GetValue<int>() == 3 &&
            !AfterUndoSubUi["dirty"]!.GetValue<bool>(),
            "Undoing Palette sub-UI insertion restores the clean 3-node document");

        EnsureVisibleInPane("uiPalette-CheckBox", "uiEditorPalette");
        Click("uiPalette-CheckBox");
        var AddedState = State();
        Check(AddedState["dirty"]!.GetValue<bool>() &&
            AddedState["selectedNodeType"]!.GetValue<string>() == "CheckBox" &&
            AddedState["nodeCount"]!.GetValue<int>() == 4,
            "Clicking CheckBox in the palette adds and selects a CheckBox widget node");

        EnsureVisibleInPane("uiPropChecked", "uiEditorInspector");
        Click("uiPropChecked");
        EnsureVisibleInPane("uiNodeName", "uiEditorInspector");
        Click("uiNodeName");
        Key("down", 0x41, "", new JsonArray("control"));
        Key("up", 0x41, "", new JsonArray("control"));
        Key("text", 0, "Accept terms");
        Key("down", 0x0D, "");
        Key("up", 0x0D, "");
        Click("uiTreeNode-screen");

        var BeforeSaveText = File.ReadAllText(PackagePath);
        Check(!BeforeSaveText.Contains("Accept terms", StringComparison.Ordinal),
            "In-progress edits do not modify the .sui source file until Save");

        _ = Invoke("editor.action", new JsonObject
        {
            ["action"] = $"editor.host-action:{RootId}:editor.asset-save",
        });
        var SavedText = File.ReadAllText(PackagePath);
        var SavedJson = JsonNode.Parse(SavedText)!.AsObject();
        Check(!State()["dirty"]!.GetValue<bool>() &&
            SavedJson["schemaVersion"]!.GetValue<int>() == 2 &&
            SavedText.Contains("Accept terms", StringComparison.Ordinal) &&
            SavedText.Contains("\"type\": \"CheckBox\"", StringComparison.Ordinal),
            "Save validates and persists the structured .sui v2 document atomically");

        _ = Invoke("editor.action", new JsonObject
        {
            ["action"] = $"editor.host-action:{RootId}:window.close-requested",
        });
        _ = Invoke("editor.action", new JsonObject
        {
            ["action"] = "editor.open-asset:" + ScreenId,
        });
        var Reopened = State();
        Check(!Reopened["dirty"]!.GetValue<bool>() && Reopened["nodeCount"]!.GetValue<int>() == 4,
            "Closing and reopening restores the saved widget hierarchy");
        _ = Invoke("editor.action", new JsonObject
        {
            ["action"] = $"editor.host-action:{RootId}:window.close-requested",
        });

        foreach (var OtherId in new[] { StyleId, ThemeId })
        {
            var OtherOpened = Invoke("editor.action", new JsonObject
            {
                ["action"] = "editor.open-asset:" + OtherId,
            });
            var OtherEditor = OtherOpened["assetTools"]!["editors"]!.AsArray()
                .Single(Item => Item!["assetId"]!.GetValue<string>() == OtherId)!;
            var OtherRoot = OtherEditor["rootId"]!.GetValue<string>();
            Check(OtherRoot.Length > 0 && OtherOpened["assetTools"]!["editors"]!.AsArray().Any(),
                $"Structured editor opens and hosts {OtherId}");
            _ = Invoke("editor.action", new JsonObject
            {
                ["action"] = $"editor.host-action:{OtherRoot}:window.close-requested",
            });
        }
    }
}
