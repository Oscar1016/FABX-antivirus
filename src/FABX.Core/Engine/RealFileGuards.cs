using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Fabx.Core.Config;
using Fabx.Core.Identity;
using Fabx.Core.Oplocks;

namespace Fabx.Core.Engine
{
    /// <summary>
    /// Oplocks on the real secret files (browser passwords, Discord session...) while the application that
    /// owns them is closed: nobody legitimate reads them then, so a reader is held until it is identified,
    /// like a decoy reader. While the owner runs nothing is held, so the application is never slowed down.
    /// An owner counts as running if any process on the machine has its exe name (less protection when two
    /// users share a browser, never a blocked browser), except a process already identified as someone else
    /// (an unsigned program called chrome.exe).
    /// </summary>
    internal sealed class RealFileGuards : IDisposable
    {
        private readonly TimeSpan _hold;
        private readonly Func<string, CancellationToken, Task> _onBreak;
        private readonly object _gate = new();
        private readonly Dictionary<string, (OplockGuard Guard, GuardedFileSpec Spec)> _guards = new(StringComparer.OrdinalIgnoreCase);
        private bool _disposed;

        public RealFileGuards(TimeSpan hold, Func<string, CancellationToken, Task> onBreak)
        {
            _hold = hold;
            _onBreak = onBreak;
        }

        /// <summary>Holds every existing file whose owner is closed; lets go of the rest.</summary>
        /// <param name="notOwners">Processes with an owner's exe name identified as someone else: PID and start time.</param>
        public void Update(IReadOnlyDictionary<string, GuardedFileSpec> files, IReadOnlyDictionary<int, DateTime>? notOwners = null)
        {
            var running = RunningExeNames(notOwners);
            var toArm = new List<OplockGuard>();
            lock (_gate)
            {
                if (_disposed) return;
                foreach (var pair in _guards.ToList())
                {
                    var keep = files.TryGetValue(pair.Key, out var spec) && !IsRunning(spec, running)
                        && pair.Value.Guard.State is not (OplockGuardState.Gone or OplockGuardState.Disposed);
                    if (keep) continue;
                    pair.Value.Guard.Dispose();
                    _guards.Remove(pair.Key);
                }
                foreach (var pair in files)
                {
                    if (_guards.ContainsKey(pair.Key) || IsRunning(pair.Value, running) || !File.Exists(pair.Key)) continue;
                    var guard = new OplockGuard(pair.Key, _hold, _onBreak);
                    _guards[pair.Key] = (guard, pair.Value);
                    toArm.Add(guard);
                }
            }
            foreach (var guard in toArm) guard.Arm();   // can wait up to a second each: never under the lock
        }

        /// <summary>The owner is starting or reading: let go of every file of this kind at once.</summary>
        public void Disarm(GuardedFileSpec spec)
        {
            lock (_gate)
            {
                foreach (var pair in _guards.Where(g => ReferenceEquals(g.Value.Spec, spec)).ToList())
                {
                    pair.Value.Guard.Dispose();
                    _guards.Remove(pair.Key);
                }
            }
        }

        public bool IsGuarded(string path)
        {
            lock (_gate) return _guards.TryGetValue(path, out var g) && g.Guard.State != OplockGuardState.Disposed;
        }

        /// <summary>Some process on the machine has the exe name of one of the owners.</summary>
        public static bool OwnerRunning(GuardedFileSpec spec) => IsRunning(spec, RunningExeNames(null));

        private static bool IsRunning(GuardedFileSpec spec, HashSet<string> running) =>
            spec.Owners.Any(o => running.Contains(Path.GetFileNameWithoutExtension(o.ExeName)));

        // One snapshot of the process list instead of one per owner.
        private static HashSet<string> RunningExeNames(IReadOnlyDictionary<int, DateTime>? notOwners)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    // Still the same process (its PID was not reused by a newer one).
                    if (notOwners is not null && notOwners.TryGetValue(p.Id, out var start)
                        && ProcessIdentity.StartTimeOf(p.Id) is { } now && (now - start).Duration() <= TimeSpan.FromSeconds(1)) continue;
                    names.Add(p.ProcessName);
                }
                catch (InvalidOperationException) { /* exited meanwhile */ }
                finally { p.Dispose(); }
            }
            return names;
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                foreach (var g in _guards.Values) g.Guard.Dispose();
                _guards.Clear();
            }
        }
    }
}
