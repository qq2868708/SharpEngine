using SharpEngine.Assets;
using SharpEngine.UI;

namespace SharpEngine.Editor;

internal static class UiEditorHostBridge
{
    internal static string? ResolveTexturePath(AssetRegistry? Assets, string AssetUriOrPath)
    {
        if (string.IsNullOrWhiteSpace(AssetUriOrPath))
        {
            return null;
        }
        var Trimmed = AssetUriOrPath.Trim();
        if (Assets is not null &&
            (Trimmed.StartsWith("engine://", StringComparison.OrdinalIgnoreCase) ||
             Trimmed.StartsWith("project://", StringComparison.OrdinalIgnoreCase)))
        {
            var Descriptor = Assets.Find(Trimmed);
            if (Descriptor is not null)
            {
                var Resolved = Assets.ResolvePath(Descriptor);
                if (Resolved is not null && TextureAsset.IsDescriptorPath(Resolved) && File.Exists(Resolved))
                {
                    try
                    {
                        var Texture = AssetContent.LoadTexture(Assets, Descriptor.Id);
                        return Texture.ResolveImagePath(Assets, Descriptor);
                    }
                    catch (Exception Error) when (Error is IOException or InvalidDataException or
                        UnauthorizedAccessException or System.Text.Json.JsonException)
                    {
                        return null;
                    }
                }
                return Resolved;
            }
        }
        return Trimmed;
    }

    internal static void UpdateCanvasHost(
        EditorAssetOpenContext Context,
        UiHost Host,
        string ViewportElementId,
        float DeltaSeconds,
        float FallbackWidth,
        float FallbackHeight)
    {
        string? OwningHostId;
        UiRect Bounds;
        var HasRect = Context.TryGetElementHostAndRect(ViewportElementId, out OwningHostId, out Bounds);
        if (HasRect && !string.IsNullOrWhiteSpace(OwningHostId) && Bounds.Width > 1.0f && Bounds.Height > 1.0f)
        {
            Host.HostId = OwningHostId;
            Host.Update(DeltaSeconds, Bounds.Width, Bounds.Height);
            return;
        }
        if (!Context.Runtime.HasLiveUi)
        {
            Host.HostId = Context.EditorRootId;
            Host.Update(DeltaSeconds, FallbackWidth, FallbackHeight);
        }
    }

    internal static IReadOnlyList<(string Id, string Label)> BuildAssetOptions(
        AssetRegistry? Assets,
        string AssetType,
        string NoneLabel)
    {
        var Options = new List<(string Id, string Label)>
        {
            (string.Empty, NoneLabel),
        };
        if (Assets is null)
        {
            return Options;
        }
        foreach (var Descriptor in Assets.Assets
            .Where(Item => Item.Exists && string.Equals(Item.Type, AssetType, StringComparison.OrdinalIgnoreCase))
            .OrderBy(Item => Item.Id, StringComparer.OrdinalIgnoreCase))
        {
            Options.Add((Descriptor.Id, $"{Descriptor.Name} ({Descriptor.Id})"));
        }
        return Options;
    }

    internal static string BuildButton(string Id, string Label, string Action, bool Enabled = true, string Class = "asset-button")
    {
        var Markup = new System.Text.StringBuilder();
        Markup.Append("<button id=\"").Append(AssetEditorInstanceUtilities.EscapeAttribute(Id))
            .Append("\" class=\"").Append(AssetEditorInstanceUtilities.EscapeAttribute(Class));
        if (!Enabled)
        {
            Markup.Append(" disabled\" disabled=\"disabled\" aria-disabled=\"true\" tabindex=\"-1\"");
        }
        else
        {
            Markup.Append("\" data-action=\"").Append(AssetEditorInstanceUtilities.EscapeAttribute(Action)).Append('"');
        }
        Markup.Append('>').Append(AssetEditorInstanceUtilities.Escape(Label)).Append("</button>");
        return Markup.ToString();
    }
}
