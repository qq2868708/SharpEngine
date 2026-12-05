using System.Text.Json.Nodes;

namespace SharpEngine.Editor;

/// <summary>Current authoring input for UI editor integrations.</summary>
public sealed record EditorUiPreviewSource(
    string AssetId,
    string SourcePath,
    string SourceText,
    long Revision,
    long DependencyRevision = 0,
    float Width = 1920,
    float Height = 1080);

public sealed record EditorUiPreviewDocument(
    string Rml,
    string SourcePath,
    float Width = 1920,
    float Height = 1080);

public interface IEditorUiPreview : IDisposable
{
    EditorUiPreviewDocument BuildDocument(EditorUiPreviewSource Source);
    bool TryHandleAction(string Action);
    JsonObject Describe();
}

public static class EditorUiAssetEditor
{
    public static IAssetEditorInstance Create(
        EditorAssetOpenContext Context,
        IEditorUiPreview Preview)
    {
        ArgumentNullException.ThrowIfNull(Preview);
        return new UiAssetEditorInstance(Context);
    }
}

public interface IAssetEditorDocumentPreview
{
    string PreviewElementId
    {
        get;
    }

    EditorUiPreviewDocument? BuildPreviewDocument();
}
