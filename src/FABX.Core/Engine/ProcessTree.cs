using System;
using System.Collections.Generic;
using System.Linq;

namespace Fabx.Core.Engine
{
    /// <summary>
    /// Parent/child links of running processes, fed by the process watcher, so a frozen stealer's
    /// children are frozen too. A child only counts if it started after its parent: Windows reuses
    /// PIDs, and an old process must not be adopted by a new one that got its parent's number.
    /// Thread-safe.
    /// </summary>
    public sealed class ProcessTree
    {
        private readonly object _gate = new();
        private readonly Dictionary<int, (int Parent, DateTime StartUtc)> _nodes = new();

        public void Started(int pid, int parentPid, DateTime startUtc)
        {
            lock (_gate) _nodes[pid] = (parentPid, startUtc);
        }

        public void Stopped(int pid)
        {
            lock (_gate) _nodes.Remove(pid);
        }

        public bool TryGetParent(int pid, out int parentPid)
        {
            lock (_gate)
            {
                var found = _nodes.TryGetValue(pid, out var node);
                parentPid = found ? node.Parent : 0;
                return found;
            }
        }

        /// <summary>When the process with this PID started, as the watcher reported it.</summary>
        public bool TryGetStart(int pid, out DateTime startUtc)
        {
            lock (_gate)
            {
                var found = _nodes.TryGetValue(pid, out var node);
                startUtc = found ? node.StartUtc : default;
                return found;
            }
        }

        /// <summary>Children, grandchildren... of <paramref name="pid"/> (not the process itself).</summary>
        public IReadOnlyList<int> Descendants(int pid)
        {
            lock (_gate)
            {
                var result = new List<int>();
                var seen = new HashSet<int> { pid };
                var queue = new Queue<int>();
                queue.Enqueue(pid);
                while (queue.Count > 0)
                {
                    var current = queue.Dequeue();
                    DateTime? currentStart = _nodes.TryGetValue(current, out var node) ? node.StartUtc : null;
                    foreach (var child in _nodes.Where(n => n.Value.Parent == current && (currentStart is null || n.Value.StartUtc >= currentStart)))
                    {
                        if (!seen.Add(child.Key)) continue;
                        result.Add(child.Key);
                        queue.Enqueue(child.Key);
                    }
                }
                return result;
            }
        }
    }
}
