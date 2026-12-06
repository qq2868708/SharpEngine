namespace SharpEngine.UI;

public sealed record UiDragPayload(
    string Kind,
    object? Data,
    string Label,
    UiWidget? SourceWidget = null,
    UiColor? AccentColor = null);

public interface IUiDragSource
{
    UiDragPayload? TryBeginDrag(float X, float Y);

    void OnDragCompleted(UiDragPayload Payload, bool Accepted);
}

public interface IUiDropTarget
{
    bool CanAcceptDrop(UiDragPayload Payload);

    bool OnDrop(UiDragPayload Payload, float X, float Y);

    void OnDragHoverChanged(UiDragPayload? Payload, bool IsHovered);
}
