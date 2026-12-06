using SharpEngine.Interop;
using SharpEngine.UI;

namespace SharpEngine.Editor;

internal delegate bool EditorCanvasPointerDelegate(
    string HostId,
    string SlotId,
    uint EventKind,
    int X,
    int Y,
    uint Button,
    uint Buttons,
    uint Modifiers,
    float WheelX,
    float WheelY,
    string ExpectedElementId,
    out bool Handled,
    out string ResultFragment);

internal delegate bool EditorCanvasKeyDelegate(
    string HostId,
    string SlotId,
    uint EventKind,
    uint KeyCode,
    uint Modifiers,
    string TextUtf8,
    out bool Handled,
    out string ResultFragment);

internal sealed class EditorNativeCanvasSlotRegistration
{
    internal EditorNativeCanvasSlotRegistration(
        string SlotId,
        UiHost Host,
        EditorCanvasPointerDelegate? CustomPointerHandler = null,
        EditorCanvasKeyDelegate? CustomKeyHandler = null)
    {
        this.SlotId = SlotId;
        this.Host = Host;
        this.CustomPointerHandler = CustomPointerHandler;
        this.CustomKeyHandler = CustomKeyHandler;
    }

    internal string SlotId
    {
        get;
    }

    internal UiHost Host
    {
        get;
    }

    internal EditorCanvasPointerDelegate? CustomPointerHandler
    {
        get;
        set;
    }

    internal EditorCanvasKeyDelegate? CustomKeyHandler
    {
        get;
        set;
    }

    internal Action? AfterInputFlush
    {
        get;
        set;
    }
}

/// <summary>Routes native 2D canvas pointer/key events and batch submissions across Editor
/// asset-editor windows, floating dock hosts, and main-editor dock panes.</summary>
internal sealed class EditorNativeCanvasRegistry
{
    private readonly object Sync = new();
    private readonly Dictionary<string, EditorNativeCanvasSlotRegistration> Slots =
        new(StringComparer.Ordinal);

    internal int Count
    {
        get
        {
            lock (Sync)
            {
                return Slots.Count;
            }
        }
    }

    internal void InstallHandlers()
    {
        NativeUiBridge.SetInputHandlers(HandlePointer, HandleKey);
    }

    internal EditorNativeCanvasSlotRegistration Register(
        string SlotId,
        UiHost Host,
        EditorCanvasPointerDelegate? CustomPointerHandler = null,
        EditorCanvasKeyDelegate? CustomKeyHandler = null,
        Action? AfterInputFlush = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(SlotId);
        ArgumentNullException.ThrowIfNull(Host);
        var Entry = new EditorNativeCanvasSlotRegistration(
            SlotId,
            Host,
            CustomPointerHandler,
            CustomKeyHandler);
        Entry.AfterInputFlush = AfterInputFlush;
        lock (Sync)
        {
            Slots[SlotId] = Entry;
        }
        return Entry;
    }

    internal void Unregister(string SlotId)
    {
        EditorNativeCanvasSlotRegistration? Removed = null;
        lock (Sync)
        {
            if (Slots.TryGetValue(SlotId, out Removed))
            {
                Slots.Remove(SlotId);
            }
        }
        if (Removed is not null)
        {
            Removed.Host.Root = null;
            unsafe
            {
                NativeUiBridge.SubmitCanvas(Removed.Host.HostId, SlotId, null);
            }
            NativeUiBridge.PublishSnapshot(Removed.Host.HostId, SlotId, "[]");
        }
    }

    internal void Clear()
    {
        EditorNativeCanvasSlotRegistration[] Snapshot;
        lock (Sync)
        {
            Snapshot = Slots.Values.ToArray();
            Slots.Clear();
        }
        for (var Index = 0; Index < Snapshot.Length; Index++)
        {
            var Item = Snapshot[Index];
            Item.Host.Root = null;
            unsafe
            {
                NativeUiBridge.SubmitCanvas(Item.Host.HostId, Item.SlotId, null);
            }
            NativeUiBridge.PublishSnapshot(Item.Host.HostId, Item.SlotId, "[]");
        }
    }

    internal bool TryGetSlot(string SlotId, out EditorNativeCanvasSlotRegistration? Registration)
    {
        lock (Sync)
        {
            return Slots.TryGetValue(SlotId, out Registration);
        }
    }

    private bool HandlePointer(
        string HostId,
        string SlotId,
        uint EventKind,
        int X,
        int Y,
        uint Button,
        uint Buttons,
        uint Modifiers,
        float WheelX,
        float WheelY,
        string ExpectedElementId,
        out bool Handled,
        out string ResultFragment)
    {
        EditorNativeCanvasSlotRegistration? Entry;
        if (!TryGetSlot(SlotId, out Entry) || Entry is null)
        {
            Handled = false;
            ResultFragment = "UI_HOST_NOT_FOUND|slot|" + SlotId + "|none|0";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(HostId) && !string.Equals(Entry.Host.HostId, HostId, StringComparison.Ordinal))
        {
            Entry.Host.HostId = HostId;
        }

        if (Entry.CustomPointerHandler is not null)
        {
            return Entry.CustomPointerHandler(
                HostId,
                SlotId,
                EventKind,
                X,
                Y,
                Button,
                Buttons,
                Modifiers,
                WheelX,
                WheelY,
                ExpectedElementId,
                out Handled,
                out ResultFragment);
        }

        var Ok = Entry.Host.DispatchPointer(
            EventKind,
            X,
            Y,
            Button,
            Buttons,
            Modifiers,
            WheelX,
            WheelY,
            ExpectedElementId,
            out Handled,
            out ResultFragment);
        if (Ok && Handled)
        {
            Entry.AfterInputFlush?.Invoke();
        }
        return Ok;
    }

    private bool HandleKey(
        string HostId,
        string SlotId,
        uint EventKind,
        uint KeyCode,
        uint Modifiers,
        string TextUtf8,
        out bool Handled,
        out string ResultFragment)
    {
        EditorNativeCanvasSlotRegistration? Entry;
        if (!TryGetSlot(SlotId, out Entry) || Entry is null)
        {
            Handled = false;
            ResultFragment = "UI_HOST_NOT_FOUND|slot|" + SlotId + "|none|0";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(HostId) && !string.Equals(Entry.Host.HostId, HostId, StringComparison.Ordinal))
        {
            Entry.Host.HostId = HostId;
        }

        if (Entry.CustomKeyHandler is not null)
        {
            return Entry.CustomKeyHandler(
                HostId,
                SlotId,
                EventKind,
                KeyCode,
                Modifiers,
                TextUtf8,
                out Handled,
                out ResultFragment);
        }

        var Ok = Entry.Host.DispatchKey(
            EventKind,
            KeyCode,
            Modifiers,
            TextUtf8,
            out Handled,
            out ResultFragment);
        if (Ok && Handled)
        {
            Entry.AfterInputFlush?.Invoke();
        }
        return Ok;
    }
}
