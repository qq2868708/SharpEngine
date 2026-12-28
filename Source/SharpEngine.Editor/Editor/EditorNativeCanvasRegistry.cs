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
    private string? ExternalDragTargetSlotId;

    internal Func<string, string, (bool Found, UiRect Bounds)>? SlotBoundsResolver
    {
        get;
        set;
    }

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
            if (string.Equals(ExternalDragTargetSlotId, SlotId, StringComparison.Ordinal))
            {
                ExternalDragTargetSlotId = null;
            }
            Removed.Host.Root = null;
            Removed.Host.ClearNativeSubmission();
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
        ExternalDragTargetSlotId = null;
        for (var Index = 0; Index < Snapshot.Length; Index++)
        {
            var Item = Snapshot[Index];
            Item.Host.Root = null;
            Item.Host.ClearNativeSubmission();
        }
    }

    internal bool TryGetSlot(string SlotId, out EditorNativeCanvasSlotRegistration? Registration)
    {
        lock (Sync)
        {
            return Slots.TryGetValue(SlotId, out Registration);
        }
    }

    internal bool HandlePointer(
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

        var EffectiveHostId = !string.IsNullOrWhiteSpace(HostId) ? HostId : Entry.Host.HostId;

        if (EventKind == 2 && Button == 1 && Entry.Host.ActiveDragPayloadState is not null)
        {
            EditorNativeCanvasSlotRegistration? TargetEntry;
            float TargetLocalX;
            float TargetLocalY;
            if (TryFindExternalSlotTarget(
                EffectiveHostId,
                SlotId,
                X,
                Y,
                out TargetEntry,
                out TargetLocalX,
                out TargetLocalY) &&
                TargetEntry is not null)
            {
                if (ExternalDragTargetSlotId is not null &&
                    !string.Equals(ExternalDragTargetSlotId, TargetEntry.SlotId, StringComparison.Ordinal))
                {
                    ClearExternalDragHover(ExternalDragTargetSlotId);
                }
                ExternalDragTargetSlotId = null;
                var Payload = Entry.Host.ActiveDragPayloadState;
                var Accepted = TargetEntry.Host.DispatchExternalDrop(Payload, TargetLocalX, TargetLocalY);
                if (Accepted)
                {
                    TargetEntry.AfterInputFlush?.Invoke();
                }
                Entry.Host.CompleteExternalDrag(Accepted);
                Entry.AfterInputFlush?.Invoke();
                Handled = true;
                ResultFragment = "\"targetElementId\":null,\"eventPath\":[],\"capture\":null";
                return true;
            }
            if (ExternalDragTargetSlotId is not null)
            {
                ClearExternalDragHover(ExternalDragTargetSlotId);
                ExternalDragTargetSlotId = null;
            }
        }
        else if (EventKind == 3 && ExternalDragTargetSlotId is not null)
        {
            ClearExternalDragHover(ExternalDragTargetSlotId);
            ExternalDragTargetSlotId = null;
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

        if (Ok && EventKind == 0 && Entry.Host.ActiveDragPayloadState is not null)
        {
            EditorNativeCanvasSlotRegistration? TargetEntry;
            float TargetLocalX;
            float TargetLocalY;
            if (TryFindExternalSlotTarget(
                EffectiveHostId,
                SlotId,
                X,
                Y,
                out TargetEntry,
                out TargetLocalX,
                out TargetLocalY) &&
                TargetEntry is not null)
            {
                if (ExternalDragTargetSlotId is not null &&
                    !string.Equals(ExternalDragTargetSlotId, TargetEntry.SlotId, StringComparison.Ordinal))
                {
                    ClearExternalDragHover(ExternalDragTargetSlotId);
                }
                ExternalDragTargetSlotId = TargetEntry.SlotId;
                var Payload = Entry.Host.ActiveDragPayloadState;
                TargetEntry.Host.DispatchExternalDragHover(Payload, TargetLocalX, TargetLocalY);
                TargetEntry.AfterInputFlush?.Invoke();
            }
            else if (ExternalDragTargetSlotId is not null)
            {
                ClearExternalDragHover(ExternalDragTargetSlotId);
                ExternalDragTargetSlotId = null;
            }
        }

        if (Ok && Handled)
        {
            Entry.AfterInputFlush?.Invoke();
        }
        return Ok;
    }

    private bool TryFindExternalSlotTarget(
        string HostId,
        string SourceSlotId,
        int SourceLocalX,
        int SourceLocalY,
        out EditorNativeCanvasSlotRegistration? TargetEntry,
        out float TargetLocalX,
        out float TargetLocalY)
    {
        TargetEntry = null;
        TargetLocalX = 0.0f;
        TargetLocalY = 0.0f;
        var Resolver = SlotBoundsResolver;
        if (Resolver is null)
        {
            return false;
        }
        var SourceResult = Resolver(HostId, SourceSlotId);
        if (!SourceResult.Found)
        {
            return false;
        }
        var SourceBounds = SourceResult.Bounds;
        var OutsideSource = SourceLocalX < 0 ||
            SourceLocalY < 0 ||
            SourceLocalX >= SourceBounds.Width ||
            SourceLocalY >= SourceBounds.Height;
        if (!OutsideSource)
        {
            return false;
        }
        var HostX = SourceBounds.X + SourceLocalX;
        var HostY = SourceBounds.Y + SourceLocalY;
        EditorNativeCanvasSlotRegistration[] Candidates;
        lock (Sync)
        {
            Candidates = Slots.Values.ToArray();
        }
        for (var Index = 0; Index < Candidates.Length; Index++)
        {
            var Candidate = Candidates[Index];
            if (string.Equals(Candidate.SlotId, SourceSlotId, StringComparison.Ordinal))
            {
                continue;
            }
            var CandidateResult = Resolver(HostId, Candidate.SlotId);
            if (!CandidateResult.Found)
            {
                continue;
            }
            var CandidateBounds = CandidateResult.Bounds;
            if (CandidateBounds.Width <= 0.0f || CandidateBounds.Height <= 0.0f)
            {
                continue;
            }
            if (CandidateBounds.Contains(HostX, HostY))
            {
                TargetEntry = Candidate;
                TargetLocalX = HostX - CandidateBounds.X;
                TargetLocalY = HostY - CandidateBounds.Y;
                return true;
            }
        }
        return false;
    }

    private void ClearExternalDragHover(string TargetSlotId)
    {
        EditorNativeCanvasSlotRegistration? PreviousEntry;
        if (TryGetSlot(TargetSlotId, out PreviousEntry) && PreviousEntry is not null)
        {
            PreviousEntry.Host.DispatchExternalDragHover(null, -1.0f, -1.0f);
            PreviousEntry.AfterInputFlush?.Invoke();
        }
    }

    internal bool HandleKey(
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

    internal bool CommitFocusedTextInputDrafts(Func<string, bool> HostPredicate)
    {
        if (HostPredicate is null)
        {
            return false;
        }

        EditorNativeCanvasSlotRegistration[] Snapshot;
        lock (Sync)
        {
            Snapshot = Slots.Values.ToArray();
        }

        var CommittedAny = false;
        for (var Index = 0; Index < Snapshot.Length; Index++)
        {
            var Entry = Snapshot[Index];
            if (!HostPredicate(Entry.Host.HostId))
            {
                continue;
            }
            var Committed = CommitHostFocusedTextInput(Entry.Host);
            if (Committed)
            {
                CommittedAny = true;
                Entry.AfterInputFlush?.Invoke();
            }
        }
        return CommittedAny;
    }

    internal bool HasFocusedTextInput(string HostId)
    {
        EditorNativeCanvasSlotRegistration[] Snapshot;
        lock (Sync)
        {
            Snapshot = Slots.Values.ToArray();
        }
        var TargetHost = string.IsNullOrWhiteSpace(HostId) ? "main" : HostId;
        for (var Index = 0; Index < Snapshot.Length; Index++)
        {
            var Entry = Snapshot[Index];
            if (!string.Equals(Entry.Host.HostId, TargetHost, StringComparison.Ordinal))
            {
                continue;
            }
            if (FindFocusedTextInput(Entry.Host) is not null)
            {
                return true;
            }
        }
        return false;
    }

    private static TextInputWidget? FindFocusedTextInput(UiHost Host)
    {
        var CurrentHost = Host;
        for (var Depth = 0; Depth < 8; Depth++)
        {
            var Focused = CurrentHost.Focused;
            if (Focused is TextInputWidget Input)
            {
                return Input;
            }
            if (Focused is UiEmbeddedHostWidget Embedded)
            {
                CurrentHost = Embedded.ChildHost;
                continue;
            }
            return null;
        }
        return null;
    }

    private static bool CommitHostFocusedTextInput(UiHost Host)
    {
        var Input = FindFocusedTextInput(Host);
        if (Input is not null && Input.HasUncommittedDraft)
        {
            return Input.CommitPendingDraft();
        }
        return false;
    }
}
