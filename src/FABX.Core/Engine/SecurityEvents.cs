using System;
using Fabx.Core.Config;

namespace Fabx.Core.Engine
{
    /// <summary>Something a watcher saw a process do.</summary>
    public abstract record SecurityEvent(int Pid, DateTime TimeUtc);

    /// <summary>Layer 1: a process opened a decoy.</summary>
    /// <param name="Spec">The decoy's configuration; the engine fills it in from its decoys when missing.</param>
    public sealed record DecoyOpened(int Pid, DateTime TimeUtc, string Path, string Label, DecoySpec? Spec = null) : SecurityEvent(Pid, TimeUtc);

    /// <summary>Layer 2: a process opened a real file with secrets.</summary>
    public sealed record GuardedFileOpened(int Pid, DateTime TimeUtc, string Path, GuardedFileSpec Spec) : SecurityEvent(Pid, TimeUtc);

    /// <summary>Layer 3: a new process started.</summary>
    public sealed record ProcessStarted(int Pid, DateTime TimeUtc, int ParentPid) : SecurityEvent(Pid, TimeUtc);
}
