using System;
using System.Collections.Generic;
using System.Linq;
using Fabx.Core.Config;
using Fabx.Core.Identity;
using Fabx.Core.Localization;
using Fabx.Core.Rules;
using Fabx.Core.State;
using static Fabx.Core.Engine.EngineText;

namespace Fabx.Core.Engine
{
    /// <summary>
    /// Decides on one event and acts: who the process is, what the rules say of it (<see cref="DecisionEngine"/>), and then it is frozen, or the user is
    /// warned, or it goes on. One action per process and level: a burst of 50 decoy opens is one freeze.
    /// </summary>
    internal sealed class EventDecider : EnginePart
    {
        private static readonly TimeSpan SignedAlertInterval = TimeSpan.FromHours(24);
        private readonly DecisionEngine _decisions;
        private readonly ProcessInspector _inspector;
        private readonly HoldRules _holds;
        private readonly DecoyKeeper _decoys;
        private readonly RealFileKeeper _realFiles;
        private readonly ProcessGroupFreezer _freezer;
        private readonly ThiefNetwork _network;
        // Under _gate. Who + what: the same signed program touching the same secret warns the user once a day.
        private readonly Dictionary<string, DateTime> _signedAlerts = new(StringComparer.OrdinalIgnoreCase);

        public EventDecider(EngineCore core, DecisionEngine decisions, ProcessInspector inspector, HoldRules holds, DecoyKeeper decoys, RealFileKeeper realFiles, ProcessGroupFreezer freezer, ThiefNetwork network) : base(core)
        {
            _decisions = decisions;
            _inspector = inspector;
            _holds = holds;
            _decoys = decoys;
            _realFiles = realFiles;
            _freezer = freezer;
            _network = network;
        }

        /// <param name="held">The open comes from the file pool: its reader was already frozen (or not) when it arrived.</param>
        internal void Handle(SecurityEvent e, ProcessIdentity? who, ProcessSnapshot? snapshot, HeldProcess? held)
        {
            if (e.Pid == OwnPid || !_inspector.InScope(e.Pid)) return;
            if (e is DecoyOpened { Spec: null } opened && _decoys.Planted.TryGetValue(opened.Path, out var planted))
                e = opened with { Spec = planted.Spec };
            // The real application already put its own files in the decoy's folder (one whose signer FABX
            // does not know, like a portable wallet): it is the one opening it, so the decoy goes, nobody freezes.
            if (e is DecoyOpened opening && _decoys.RealAppTookOver(opening.Path))
            {
                _decoys.RetireDecoyAt(opening.Path);
                return;
            }
            var preFrozen = false;
            var gone = false;
            var identity = who;
            // The real application of a decoy is starting: its decoys go before it can use them.
            if (who is not null && e is ProcessStarted) _decoys.RetireForRealApp(who.ImagePath);
            if (identity is null)
            {
                var live = ProcessIdentity.Peek(e.Pid);
                if (live is not null && e is ProcessStarted && live.StartTimeUtc <= e.TimeUtc) _decoys.RetireForRealApp(live.ImagePath);
                if (live is not null && live.StartTimeUtc <= e.TimeUtc)
                {
                    // Starting a program has no consequence (0.3.0): an ordinary start is never hashed nor checked for a signature.
                    if (e is ProcessStarted started && !_holds.StartMatters(live, started.ParentPid)) return;
                    lock (_gate)
                        if (_known.RankOf((live.Pid, live.StartTimeUtc)) >= FreezeRank)
                        {
                            if (held?.Take() == true) _act.Resume(live.Pid);   // frozen meanwhile by another event
                            return;
                        }
                    if (held is null && _holds.ShouldHoldWhileIdentifying(e, live)) preFrozen = _act.Freeze(live.Pid, live.StartTimeUtc);
                    identity = _inspector.Identify(live, e.TimeUtc);
                    if (identity is null && (preFrozen || held?.Take() == true)) { _act.Resume(live.Pid); preFrozen = false; }
                    snapshot = live;
                }
                if (identity is null && snapshot is not null && snapshot.StartTimeUtc <= e.TimeUtc && e is not ProcessStarted)
                {
                    // The reader already exited (cmd /c copy...): identify it from its image file.
                    identity = _inspector.IdentifyFromImage(snapshot);
                    gone = true;
                }
                if (identity is null)
                {
                    ReportUnidentified(e);
                    return;
                }
            }

            var isStart = e is ProcessStarted;
            var isBrowser = isStart && ProcessRules.IsBrowser(_config, identity);
            // How a browser was launched, and by whom, decides whether it is driven to steal cookies.
            if (isBrowser && e is ProcessStarted browserStart)
                e = browserStart with
                {
                    CommandLine = browserStart.CommandLine ?? ProcessIdentity.CommandLineOf(identity.Pid),
                    Parent = browserStart.Parent ?? _inspector.IdentifyParent(identity),
                };
            if (isStart) _realFiles.NoteImpostor(identity);
            var parentFrozen = isStart && _inspector.IsParentFrozen(identity);

            var toBlock = new List<ProcessIdentity>();
            var said = new List<EngineAlert>();   // written to the history once the gate is free
            if (held?.Take() == true) preFrozen = true;
            string? retire;
            GuardedFileSpec? disarm;
            try { (retire, disarm) = DecideAndAct(e, identity, preFrozen, gone, parentFrozen, toBlock, said); }
            catch
            {
                if (preFrozen) held?.Hold();   // no decision: the pool undoes the pre-freeze
                throw;
            }
            // The owner itself is reading its file: it is open now, so its files are no longer held.
            if (disarm is not null) _realFiles.LetGo(disarm);
            foreach (var alert in said) SafeAlert(alert);
            // A thief that is caught also loses its internet at once (a firewall call, so never under the lock).
            if (toBlock.Count > 0) _network.CutNetwork(toBlock);
            if (retire is not null) _decoys.RetireDecoyAt(retire);
            if (!said.Any(alert => alert.Verdict == Verdict.Freeze)) return;
            Bump();    // again: who came for the history before that line was in it comes back
            Flush();   // last: nothing that stops a thief waits for the disk
        }

        /// <returns>A decoy path to retire and real files to let go of, once the lock is released.</returns>
        private (string? Retire, GuardedFileSpec? Disarm) DecideAndAct(SecurityEvent e, ProcessIdentity identity, bool preFrozen, bool gone, bool parentFrozen, List<ProcessIdentity> toBlock, List<EngineAlert> said)
        {
            lock (_gate)
            {
                var key = (identity.Pid, identity.StartTimeUtc);
                var done = _known.RankOf(key);
                if (done >= FreezeRank)
                {
                    if (preFrozen) _act.Resume(identity.Pid);   // frozen meanwhile by another event: undo our extra suspend
                    return (null, null);
                }

                var decision = _decisions.Decide(e, identity, _state, DateTime.UtcNow);
                PendingFreeze? joined = null;
                if (parentFrozen && !_holds.IsNeverFreeze(identity))
                {
                    decision = new Decision(Verdict.Freeze, Reasons.ChildOfFrozen.With());
                    joined = _inspector.PendingOf(identity.ParentPid);
                }
                if (gone) decision = AfterExit(decision);
                decision = QuietRepeatedSignedAlert(e, identity, decision);
                // Every decoy the real application opens is retired, even when its alert is not repeated.
                var retire = decision.RetireDecoy && e is DecoyOpened opened ? opened.Path : null;
                var disarm = decision.Verdict == Verdict.Ignore && e is GuardedFileOpened g && ProcessRules.IsOwner(g.Spec, identity) ? g.Spec : null;

                if (decision.Verdict == Verdict.Ignore)
                {
                    if (preFrozen) _act.Resume(identity.Pid);
                    return (retire, disarm);
                }
                // One action and one alert per process and level: a burst of 50 decoy opens is one freeze.
                var rank = RankOf(decision.Verdict);
                if (done >= rank)
                {
                    if (preFrozen) _act.Resume(identity.Pid);
                    return (retire, disarm);
                }
                _known.SetRank(key, rank);
                if (rank == FreezeRank)
                {
                    _freezer.Freeze(e, decision, identity, preFrozen, toBlock, said, joined);
                    return (retire, disarm);
                }
                if (preFrozen) _act.Resume(identity.Pid);
                said.Add(new EngineAlert(decision.Verdict, decision.Text, identity, ResourceOf(e), DateTime.UtcNow));
                return (retire, disarm);
            }
        }

        /// <summary>Tests only: the time the once-a-day rule of signed warnings goes by.</summary>
        internal Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;

        /// <summary>
        /// A warning about a validly signed program is shown to the tray at most once every 24 hours per program and resource; the
        /// repeats are only written to the history. Under <c>_gate</c>.
        /// </summary>
        private Decision QuietRepeatedSignedAlert(SecurityEvent e, ProcessIdentity who, Decision decision)
        {
            if (!decision.SignedProgram || decision.Verdict != Verdict.AlertOnly) return decision;
            var program = who.Sha256.Length > 0 ? who.Sha256 : (who.Signature.Signer ?? "") + "|" + ExeNameOf(who.ImagePath);
            var key = program + "|" + (ResourceOf(e) ?? e.GetType().Name);
            var now = Clock();
            if (_signedAlerts.TryGetValue(key, out var last) && now - last < SignedAlertInterval)
                return decision with { Verdict = Verdict.LogOnly };
            _signedAlerts[key] = now;
            DropOldest(_signedAlerts, KnownProcesses.Capacity);
            return decision;
        }

        private void ReportUnidentified(SecurityEvent e)
        {
            // Gone before anything could be read, or its PID now belongs to a newer process.
            switch (e)
            {
                case DecoyOpened d:
                    SafeAlert(new EngineAlert(Verdict.AlertOnly, Reasons.GoneDecoy.With(e.Pid, d.Label), null, d.Path, DateTime.UtcNow));
                    break;
                case GuardedFileOpened g:
                    SafeAlert(new EngineAlert(Verdict.LogOnly, Reasons.GoneGuarded.With(e.Pid, g.Spec.Label), null, g.Path, DateTime.UtcNow));
                    break;
            }
        }

        // A process that already exited cannot be frozen or cut off: what would have been done is reported.
        private static Decision AfterExit(Decision d) => d.Verdict switch
        {
            Verdict.Freeze => new Decision(Verdict.AlertOnly, Reasons.AlreadyExited.With(d.Text), SignedProgram: d.SignedProgram),
            _ => d,
        };

        private static int RankOf(Verdict v) => v switch
        {
            Verdict.LogOnly => 1,
            Verdict.AlertOnly => 2,
            Verdict.Freeze => FreezeRank,
            _ => 0,
        };
    }
}
