using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Fabx.Core.Config;
using Fabx.Core.Identity;
using Fabx.Core.Rules;
using static Fabx.Core.Engine.EngineText;

namespace Fabx.Core.Engine
{
    /// <summary>
    /// The user's real files that FABX guards. While the application that owns them is closed they are held with an oplock, so a reader waits until
    /// it is identified; the moment the application starts they are let go.
    /// </summary>
    internal sealed class RealFileKeeper : EnginePart
    {
        private static readonly TimeSpan OwnerExitDelay = TimeSpan.FromSeconds(5);
        private volatile GuardedFiles _guarded = new();
        private volatile RealFileGuards? _realGuards;
        private Timer? _realGuardsTimer;
        private readonly HashSet<int> _ownerPids = new();

        public RealFileKeeper(EngineCore core) : base(core) { }
        private readonly Dictionary<int, DateTime> _notOwners = new();   // under the _ownerPids lock

        /// <summary>Holds the real files whose application is closed (only with <see cref="FabxConfig.HoldRealFiles"/> and the file watcher running).</summary>
        internal void UpdateRealGuards()
        {
            if (!_config.HoldRealFiles) return;
            RealFileGuards guards;
            var created = false;
            lock (_gate)
            {
                if (_core.Disposed || !_core.FilesStarted) return;
                if (_realGuards is null)
                {
                    _realGuards = new RealFileGuards(TimeSpan.FromMilliseconds(_config.HoldTimeoutMs), _core.OnHeldFileBreak);
                    _realGuardsTimer = new Timer(_ => UpdateRealGuardsSafely(), null, Timeout.Infinite, Timeout.Infinite);
                    created = true;
                }
                guards = _realGuards;
            }
            if (created)
            {
                // Owners already running when FABX starts: their exit must hold the files again too.
                foreach (var p in System.Diagnostics.Process.GetProcesses())
                {
                    try { if (OwnerSpecs(p.ProcessName + ".exe").Count > 0) lock (_ownerPids) _ownerPids.Add(p.Id); }
                    catch (InvalidOperationException) { }
                    finally { p.Dispose(); }
                }
            }
            Dictionary<int, DateTime> notOwners;
            lock (_ownerPids) notOwners = new Dictionary<int, DateTime>(_notOwners);
            guards.Update(_guarded.Exact, notOwners);
        }

        private void UpdateRealGuardsSafely()
        {
            try { UpdateRealGuards(); }
            catch (Exception e) when (e is not OutOfMemoryException) { _core.OnError(e); }
        }

        /// <summary>The specs whose application has this exe name.</summary>
        internal IReadOnlyList<GuardedFileSpec> OwnerSpecs(string exe) => _guarded.OwnedBy(exe);

        // On the ETW thread, before identifying anything: the application must find its files free at once.
        internal void OnOwnerMaybeStarted(int pid, string imageFileName)
        {
            if (_realGuards is not { } guards || string.IsNullOrEmpty(imageFileName)) return;
            var specs = OwnerSpecs(Path.GetFileName(imageFileName));
            if (specs.Count == 0) return;
            lock (_ownerPids) _ownerPids.Add(pid);
            foreach (var spec in specs) guards.Disarm(spec);
        }

        /// <summary>
        /// A program with an owner's exe name that is not that owner (an unsigned chrome.exe): it no longer counts as
        /// the application running, so the files it freed when it started are held again, before it is let go
        /// (a new program from a user folder is held while it is identified).
        /// </summary>
        internal void NoteImpostor(ProcessIdentity who)
        {
            if (_realGuards is null || who.ImagePath.Length == 0) return;
            var specs = OwnerSpecs(ExeNameOf(who.ImagePath));
            if (specs.Count == 0 || specs.Any(s => ProcessRules.IsOwner(s, who))) return;
            lock (_ownerPids)
            {
                _ownerPids.Remove(who.Pid);
                _notOwners[who.Pid] = who.StartTimeUtc;
                DropOldest(_notOwners, KnownProcesses.Capacity);
            }
            UpdateRealGuardsSafely();
        }

        // A few seconds after an owner closes, its files are held again (one update for a burst of exits).
        internal void OnOwnerMaybeStopped(int pid)
        {
            bool wasOwner;
            lock (_ownerPids)
            {
                _notOwners.Remove(pid);
                wasOwner = _ownerPids.Remove(pid);
            }
            if (!wasOwner) return;
            lock (_gate) _realGuardsTimer?.Change(OwnerExitDelay, Timeout.InfiniteTimeSpan);
        }

        internal bool IsRealFileHeld(string path) => _realGuards?.IsGuarded(path) == true;

        /// <summary>The guarded files as they are now (a new Chrome profile, a file that went away).</summary>
        internal void Resolve(IEnumerable<string> decoyPaths) => _guarded = GuardedFiles.Resolve(_config, _options.Profiles, decoyPaths);

        internal GuardedFiles Guarded => _guarded;

        /// <summary>This one is open now, by its own application: it is no longer held.</summary>
        internal void LetGo(GuardedFileSpec spec) => _realGuards?.Disarm(spec);

        internal void Dispose()
        {
            lock (_gate) _realGuardsTimer?.Dispose();
            _realGuards?.Dispose();
        }
    }
}
