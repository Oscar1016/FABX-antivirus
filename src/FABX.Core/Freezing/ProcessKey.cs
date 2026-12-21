using System;

namespace Fabx.Core.Freezing
{
    /// <summary>A process by PID and start time: the PID alone can be reused by another program, so actions on a process always carry both.</summary>
    public sealed record ProcessKey(int Pid, DateTime StartUtc);
}
