using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Editor;
using SharpEngine.UI;

namespace SharpEngine.EditorValidation;

/// <summary>Focused validation of structured UI, Theme, and Style asset documents,
/// schema validation, diagnostics, Undo/Redo transactions, and atomic save.</summary>
internal static class UiEditorValidation
{
    internal static void Run(string Root, Action<bool, string> Check)
    {
        var Folder = Directory.CreateDirectory(Path.Combine(Root, "UiEditorValidation", "Content", "UI"));

        var ThemePath = Path.Combine(Folder.FullName, "EditorValidation.suitheme");
        var Theme = UiThemeAsset.CreateDefault("Editor Theme");
        File.WriteAllText(ThemePath, Theme.Serialize());
        var ThemeAsset = new AssetDescriptor
        {
            Id = "project://ui/editor-theme",
            Type = UiThemeAsset.AssetType,
            Name = "Editor Theme",
            RelativePath = "UI/EditorValidation.suitheme",
            Source = AssetSource.Project,
        };
        var ThemeDoc = new TextAssetAuthoringDocument(ThemeAsset, ThemePath, Source =>
        {
            var Diags = new List<AssetDocumentDiagnostic>();
            try
            {
                _ = UiThemeAsset.Parse(Source);
            }
            catch (Exception Error)
            {
                Diags.Add(new AssetDocumentDiagnostic("error", "SEUITHEME_INVALID", Error.Message));
            }
            return Diags;
        });

        var UpdatedTheme = UiThemeAsset.Create(
            "Updated Theme",
            Theme.Colors,
            Theme.FontSizes,
            Theme.Radii,
            Theme.Spacing);
        Check(ThemeDoc.Replace(UpdatedTheme.Serialize()) && ThemeDoc.IsDirty && ThemeDoc.CanUndo,
            "Theme document edits mark dirty and push Undo transaction");
        ThemeDoc.Undo();
        Check(!ThemeDoc.IsDirty && UiThemeAsset.Parse(ThemeDoc.Source).Name == "Editor Theme",
            "Theme Undo restores savepoint cleanly");
        ThemeDoc.Redo();
        ThemeDoc.Save();
        Check(!ThemeDoc.IsDirty && UiThemeAsset.Load(ThemePath).Name == "Updated Theme",
            "Theme Redo and Save persist atomically");

        var StylePath = Path.Combine(Folder.FullName, "EditorValidation.suistyle");
        var Style = UiStyleAsset.Create(
            "Validation Style",
            "project://ui/editor-theme",
            new Dictionary<string, UiStylePresetData>(StringComparer.Ordinal)
            {
                ["btn.main"] = new UiStylePresetData
                {
                    TargetKind = "Button",
                    Normal = new UiStyleStateData
                    {
                        Background = "accent.primary",
                        TextColor = "#ffffff",
                    },
                    CornerRadius = "md",
                },
            });
        File.WriteAllText(StylePath, Style.Serialize());
        Check(UiStyleAsset.Load(StylePath).Styles["btn.main"].TargetKind == "Button",
            "Style asset round-trips preset target kinds and state tokens");

        var UiPath = Path.Combine(Folder.FullName, "EditorValidation.sui");
        var Doc = UiDocumentAsset.Create(
            "Validation Screen",
            new UiWidgetNode
            {
                Id = "screen",
                Type = "VerticalStack",
                Children =
                [
                    new UiWidgetNode
                    {
                        Id = "headline",
                        Type = "Text",
                        Props = new UiWidgetPropsData
                        {
                            Text = "Initial Title",
                        },
                    },
                    new UiWidgetNode
                    {
                        Id = "continue",
                        Type = "Button",
                        StyleId = "btn.main",
                        Props = new UiWidgetPropsData
                        {
                            Text = "Continue",
                        },
                    },
                ],
            },
            Theme: "project://ui/editor-theme",
            Styles: ["project://ui/editor-style"],
            DesignSamples: new Dictionary<string, JsonObject>(StringComparer.Ordinal)
            {
                ["default"] = new JsonObject
                {
                    ["screen"] = new JsonObject
                    {
                        ["title"] = "Sample Headline",
                    },
                },
            });
        File.WriteAllText(UiPath, Doc.Serialize());

        var ReloadedDoc = UiDocumentAsset.Load(UiPath);
        Check(ReloadedDoc.Root.Id == "screen" &&
            ReloadedDoc.DescendantsAndSelf().Count() == 3 &&
            ReloadedDoc.DesignSamples.ContainsKey("default"),
            "UiDocumentAsset v2 round-trips widget hierarchy and designSamples cleanly");

        var StrippedDoc = ReloadedDoc.WithoutDesignSamples();
        Check(StrippedDoc.DesignSamples.Count == 0 && !StrippedDoc.Serialize().Contains("designSamples", StringComparison.Ordinal),
            "WithoutDesignSamples strips editor-only preview payloads for cooked game builds");

        var DuplicateIdRejected = false;
        try
        {
            UiDocumentAsset.Create(
                "Duplicate",
                new UiWidgetNode
                {
                    Id = "dup",
                    Type = "VerticalStack",
                    Children =
                    [
                        new UiWidgetNode
                        {
                            Id = "dup",
                            Type = "Text",
                        },
                    ],
                });
        }
        catch (InvalidDataException)
        {
            DuplicateIdRejected = true;
        }
        Check(DuplicateIdRejected, "UiDocumentAsset rejects duplicate widget node IDs in the same document");

        var InvalidBindingModeRejected = false;
        try
        {
            UiDocumentAsset.Parse("{\"schemaVersion\":2,\"name\":\"BadBinding\",\"root\":{\"id\":\"r\",\"type\":\"Text\",\"bindings\":{\"Text\":{\"path\":\"a.b\",\"mode\":\"InvalidMode\"}}}}");
        }
        catch (InvalidDataException)
        {
            InvalidBindingModeRejected = true;
        }
        Check(InvalidBindingModeRejected, "UiDocumentAsset rejects invalid property binding modes");
    }
}
