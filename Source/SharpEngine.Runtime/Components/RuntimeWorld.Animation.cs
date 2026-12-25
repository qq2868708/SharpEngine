using SharpEngine.Logging;

namespace SharpEngine.Components;

public sealed partial class RuntimeWorld
{
    // One diagnostic per offending id keeps the per-frame report list bounded.
    private readonly HashSet<string> ReportedMovementConflicts = new(StringComparer.Ordinal);

    internal void ReportMovementConflict(string Code, string ComponentId, string Message)
    {
        if (ReportedMovementConflicts.Add(Code + "\n" + ComponentId))
        {
            Report(Code, ComponentId, "Finalize", new InvalidOperationException(Message));
        }
    }

    /// <summary>A supported composition decision: recorded once as a warning, never as a failure.</summary>
    internal void ReportMovementNote(string Code, string ComponentId, string Message)
    {
        if (!ReportedMovementConflicts.Add(Code + "\n" + ComponentId))
        {
            return;
        }
        SharpLog.Warning("Component", Message,
            new Dictionary<string, string>
            {
                ["componentId"] = ComponentId,
                ["code"] = Code,
                ["stage"] = "Finalize",
            });
    }

    internal void ClearMovementConflictHistory()
    {
        ReportedMovementConflicts.Clear();
    }
}
