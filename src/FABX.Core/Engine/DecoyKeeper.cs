using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Fabx.Core.Config;
using Fabx.Core.Decoys;
using Fabx.Core.Localization;
using Fabx.Core.Oplocks;
using Fabx.Core.State;

namespace Fabx.Core.Engine
{
    /// <summary>
    /// The decoys FABX created: planted, held with an oplock while they are there, and retired when the real application appears. Only an intact file of
    /// the inventory is ever treated as one.
    /// </summary>
    internal sealed class DecoyKeeper : EnginePart
    {
        // Replaced whole, never changed in place: the ETW and oplock threads read it without the lock.
        private volatile IReadOnlyDictionary<string, PlantedDecoy> _decoys = new Dictionary<string, PlantedDecoy>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, OplockGuard> _guards = new(StringComparer.OrdinalIgnoreCase);

        public DecoyKeeper(EngineCore core) : base(core) { }

        /// <summary>What is watched changed.</summary>
        public Action WatchedChanged { get; set; } = () => { };

        /// <summary>The decoys being watched now, by path.</summary>
        public IReadOnlyDictionary<string, PlantedDecoy> Planted => _decoys;

        /// <summary>The decoys being watched now (FABX created them and they are intact).</summary>
        internal IReadOnlyCollection<string> DecoyPaths => _decoys.Keys.ToList();

        /// <summary>
        /// The decoy files to guard: only files FABX itself created (listed in the inventory with the same
        /// hash). A file at a decoy path that FABX did not create, or that changed since, is the user's real
        /// data (a real wallet): treating it as a decoy would freeze its own app, so it is only reported.
        /// Missing decoys are skipped.
        /// </summary>
        internal static (Dictionary<string, DecoySpec> Decoys, List<string> RealFiles) ResolveDecoys(FabxConfig config, IReadOnlyList<UserProfile> profiles, FabxState state)
        {
            var decoys = new Dictionary<string, DecoySpec>(StringComparer.OrdinalIgnoreCase);
            var realFiles = new List<string>();
            // Left over in a folder the real application took over: being retired, never a decoy again.
            var orphans = DecoyPlanter.OrphanItems(config, profiles, state);
            foreach (var decoy in config.Decoys)
            {
                foreach (var path in PathPattern.ExpandForAll(decoy.Path, profiles))
                {
                    if (decoys.ContainsKey(path) || orphans.Contains(path) || !File.Exists(path)) continue;
                    if (DecoyPlanter.IsIntactDecoy(state, path)) decoys[path] = decoy;
                    else realFiles.Add(path);
                }
            }
            return (decoys, realFiles);
        }

        /// <summary>The decoys of an older FABX are renewed (see <see cref="RenewDecoys"/>), then the missing ones are planted.</summary>
        internal void RenewAndPrepareDecoys()
        {
            RenewDecoys();
            PrepareDecoys();
        }

        /// <summary>
        /// A state from before <see cref="FabxState.CurrentDecoyGeneration"/> holds decoys made from the first fixed templates, dated on
        /// installation day: every intact decoy FABX created is retired (<see cref="DecoyPlanter.RetireAll"/> deletes only what still has
        /// the recorded hash, and FABX's own empty folders), and <see cref="PrepareDecoys"/> then plants them again. What could not be retired
        /// (in use) stays, the generation stays too, and the next start tries again. Only at start, before the watchers.
        /// </summary>
        internal void RenewDecoys()
        {
            int retired;
            lock (_gate)
            {
                if (_state.DecoyGeneration >= FabxState.CurrentDecoyGeneration) return;
                retired = DecoyPlanter.RetireAll(_state).Removed.Count;
                if (_state.Inventory.Count == 0) _state.DecoyGeneration = FabxState.CurrentDecoyGeneration;
                Save();
            }
            Flush();
            if (retired > 0) SafeAlert(new EngineAlert(Verdict.LogOnly, Reasons.DecoysRenewed.With(retired), null, null, DateTime.UtcNow));
        }

        /// <summary>
        /// Creates the missing decoys (golden rule, <see cref="DecoyPlanter"/>), saves the inventory and starts
        /// treating every intact decoy as one. Called by <see cref="Start"/> before the watchers.
        /// </summary>
        internal void PrepareDecoys()
        {
            PlantReport report;
            lock (_gate)
            {
                report = DecoyPlanter.Plant(_config, _options.Profiles, _state, DateTime.UtcNow);
                if (report.Created.Count > 0) Save();
            }
            Flush();   // a decoy that is not in the saved inventory would be taken for a real file after a power cut
            SafeAlert(new EngineAlert(Verdict.LogOnly, PlantSummary(report), null, null, DateTime.UtcNow));
            foreach (var path in LoadDecoys())
                SafeAlert(new EngineAlert(Verdict.LogOnly, Reasons.DecoyOnRealFile.With(path), null, path, DateTime.UtcNow));
        }

        internal static ReasonText PlantSummary(PlantReport report)
        {
            if (report.Skipped.Count == 0) return Reasons.PlantSummary.With(report.Created.Count, 0);
            var why = report.Skipped.GroupBy(s => s.Reason).Select(g => Reasons.Counted.With(g.Key, g.Count())).ToList();
            return Reasons.PlantSummarySkipped.With(report.Created.Count, report.Skipped.Count, Reasons.Join(why[0], why.Skip(1).ToArray()));
        }

        /// <summary>Resolves the intact decoys and where their real application would live; returns the real files found at decoy paths.</summary>
        internal List<string> LoadDecoys()
        {
            // All under the lock, published too: a decoy retired meanwhile must not come back from a stale map.
            lock (_gate) return LoadDecoysLocked();
        }

        private List<string> LoadDecoysLocked()
        {
            var resolved = ResolveDecoys(_config, _options.Profiles, _state);
            var planted = new Dictionary<string, PlantedDecoy>(StringComparer.OrdinalIgnoreCase);
            // Per profile: Ana's Exodus starting retires Ana's decoy, not Bea's.
            foreach (var profile in _options.Profiles)
            {
                foreach (var spec in _config.Decoys)
                {
                    foreach (var path in PathPattern.Expand(spec.Path, profile).Where(resolved.Decoys.ContainsKey))
                    {
                        if (planted.ContainsKey(path)) continue;
                        var folder = Path.GetDirectoryName(path) ?? "";
                        var root = spec.Root.Length == 0 || spec.Root.IndexOf('*') >= 0 ? null
                            : PathPattern.Expand(spec.Root, profile).FirstOrDefault(r => DecoyPlanter.IsSameOrUnderFolder(folder, r));
                        var prefixes = spec.RealAppMarkers.Where(m => m.IndexOf('*') < 0).SelectMany(m => PathPattern.Expand(m, profile)).ToList();
                        if (root is not null) prefixes.Add(root);
                        planted[path] = new PlantedDecoy(path, spec, root, prefixes);
                    }
                }
            }
            foreach (var path in planted.Keys) _core.HoldSignals.Watch(path);
            _decoys = planted;
            return resolved.RealFiles;
        }

        /// <summary>Holds every decoy with an oplock, so a reader waits until it is identified and frozen.</summary>
        internal void GuardDecoys()
        {
            var hold = TimeSpan.FromMilliseconds(_config.HoldTimeoutMs);
            var toArm = new List<OplockGuard>();
            lock (_gate)
            {
                if (_core.Disposed) return;
                foreach (var path in _decoys.Keys)
                {
                    if (_guards.ContainsKey(path) || !File.Exists(path)) continue;
                    var guard = new OplockGuard(path, hold, _core.OnHeldFileBreak);
                    _guards[path] = guard;
                    toArm.Add(guard);
                }
            }
            foreach (var guard in toArm) guard.Arm();
        }

        /// <summary>Oplocks on the decoys there are now: new ones held, retired ones and deleted ones let go.</summary>
        internal void RefreshGuards()
        {
            bool filesStarted;
            lock (_gate)
            {
                foreach (var pair in _guards.ToList())
                {
                    if (_decoys.ContainsKey(pair.Key) && pair.Value.State is not (OplockGuardState.Gone or OplockGuardState.Disposed)) continue;
                    pair.Value.Dispose();
                    _guards.Remove(pair.Key);
                }
                filesStarted = _core.FilesStarted;
            }
            if (filesStarted) GuardDecoys();
        }

        internal bool RealAppTookOver(string decoyPath)
        {
            if (!_decoys.TryGetValue(decoyPath, out var planted) || planted.Root is null) return false;
            lock (_gate) return DecoyPlanter.IsTakenOver(planted.Root, _state);
        }

        /// <summary>A process starting from inside a decoy's real-app folder retires that decoy first.</summary>
        internal void RetireForRealApp(string imagePath)
        {
            if (string.IsNullOrEmpty(imagePath)) return;
            foreach (var planted in _decoys.Values.ToList())
                if (planted.RealAppPrefixes.Any(prefix => DecoyPlanter.IsSameOrUnderFolder(imagePath, prefix)))
                    RetireDecoyAt(planted.Path);
        }

        /// <summary>FABX's decoy folders where the real application has appeared: their decoys go, the application's files stay.</summary>
        internal void RetireRealAppRoots()
        {
            IReadOnlyList<string> roots;
            HashSet<string> orphans;
            lock (_gate)
            {
                roots = DecoyPlanter.RealAppRoots(_config, _options.Profiles, _state);
                orphans = DecoyPlanter.OrphanItems(_config, _options.Profiles, _state);
            }
            if (roots.Count == 0 && orphans.Count == 0) return;
            foreach (var planted in _decoys.Values.Where(d => d.Root is not null && roots.Contains(d.Root, StringComparer.OrdinalIgnoreCase)).ToList())
                RetireDecoyAt(planted.Path);
            // What is left there (a decoy deleted by hand, one that was in use) leaves the inventory too,
            // and what was left before because it was in use is tried again.
            lock (_gate)
            {
                DecoyPlanter.Retire(_state, i => orphans.Contains(i.Path) || roots.Any(r => DecoyPlanter.IsSameOrUnderFolder(i.Path, r)));
                Save();
            }
        }

        /// <summary>
        /// The real application appeared: stop treating the decoy as one, then delete it and FABX's folders
        /// above it (only what is still FABX's; see <see cref="DecoyPlanter.Retire"/>).
        /// </summary>
        internal void RetireDecoyAt(string path, ReasonText? reason = null)
        {
            PlantedDecoy? planted;
            lock (_gate)
            {
                if (!_decoys.TryGetValue(path, out planted)) return;
                var remaining = new Dictionary<string, PlantedDecoy>(StringComparer.OrdinalIgnoreCase);
                foreach (var pair in _decoys)
                    if (!string.Equals(pair.Key, path, StringComparison.OrdinalIgnoreCase)) remaining[pair.Key] = pair.Value;
                _decoys = remaining;
                // Lets go of the decoy at once: a reader held by its oplock continues.
                if (_guards.TryGetValue(path, out var guard))
                {
                    guard.Dispose();
                    _guards.Remove(path);
                }
                // In the same lock: a self-check resolving decoys meanwhile must find it gone from the inventory.
                DecoyPlanter.Retire(_state, i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase)
                    || (i.Kind == CreatedKind.Folder && planted.Root is not null && DecoyPlanter.IsSameOrUnderFolder(i.Path, planted.Root)));
                Save();
            }
            Flush();
            WatchedChanged();
            SafeAlert(new EngineAlert(Verdict.LogOnly, reason ?? Reasons.DecoyRetiredRealApp.With(planted.Spec.Label), null, path, DateTime.UtcNow));
        }

        /// <param name="Root">FABX's highest folder for this decoy, if it created one.</param>
        /// <param name="RealAppPrefixes">Folders (markers and root) a program of the real application runs from.</param>
        internal sealed record PlantedDecoy(string Path, DecoySpec Spec, string? Root, IReadOnlyList<string> RealAppPrefixes);

        /// <summary>The self-check's part: decoys of real applications that appeared go, missing ones are planted.</summary>
        internal void Renew()
        {
            RetireRealAppRoots();
            PlantReport report;
            lock (_gate)
            {
                report = DecoyPlanter.Plant(_config, _options.Profiles, _state, DateTime.UtcNow);
                if (report.Created.Count > 0) Save();
            }
            Flush();
            LoadDecoys();   // real files at decoy paths were reported at start; not again every few minutes
            foreach (var path in report.Created)
                SafeAlert(new EngineAlert(Verdict.LogOnly, Reasons.DecoyCreated.With(_decoys.TryGetValue(path, out var p) ? p.Spec.Label : path), null, path, DateTime.UtcNow));
        }

        internal void Dispose()
        {
            List<OplockGuard> guards;
            lock (_gate) guards = _guards.Values.ToList();
            foreach (var guard in guards) guard.Dispose();
        }
    }
}
