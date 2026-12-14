using System;
using System.Collections.Generic;
using System.Linq;

namespace Fabx.Ui
{
    /// <summary>
    /// The environment variables that make .NET load a profiler DLL (docs/diseno.md 5.1): COR_ENABLE_PROFILING, any COR_PROFILER* and any
    /// COMPlus_*. The approval helper refuses to run when one is present. Pure: the caller passes the names.
    /// </summary>
    public static class ProfilerEnvironment
    {
        /// <summary>The names (as given) that are profiler variables, in the order given.</summary>
        public static IReadOnlyList<string> Offending(IEnumerable<string> names) =>
            names.Where(n => n.Equals("COR_ENABLE_PROFILING", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("COR_PROFILER", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("COMPlus_", StringComparison.OrdinalIgnoreCase)).ToList();
    }
}
