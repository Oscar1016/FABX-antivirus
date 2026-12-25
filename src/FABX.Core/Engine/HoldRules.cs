using System;
using System.Linq;
using Fabx.Core.Identity;
using Fabx.Core.Rules;
using static Fabx.Core.Engine.EngineText;

namespace Fabx.Core.Engine
{
    /// <summary>
    /// Which programs matter when they start or open something, which ones stop while they are identified, and which ones are never frozen.
    /// </summary>
    internal sealed class HoldRules : EnginePart
    {
        private readonly DecisionEngine _decisions;
        private readonly ProcessInspector _inspector;
        private readonly RealFileKeeper _realFiles;

        public HoldRules(EngineCore core, DecisionEngine decisions, ProcessInspector inspector, RealFileKeeper realFiles) : base(core)
        {
            _decisions = decisions;
            _inspector = inspector;
            _realFiles = realFiles;
        }

        /// <summary>
        /// Whether a process start needs to be identified at all, decided from what is cheap to read (image path, parent): the program
        /// is a configured browser (by exe name), has the exe name of a guarded file's owner (the impostor check), or its parent is frozen.
        /// Every other start is none of FABX's business.
        /// </summary>
        internal bool StartMatters(ProcessSnapshot live, int parentPid)
        {
            var exe = ExeNameOf(live.ImagePath);
            if (exe.Length > 0)
            {
                if (_config.Browsers.Any(b => string.Equals(b, exe, StringComparison.OrdinalIgnoreCase))) return true;
                if (_realFiles.OwnerSpecs(exe).Count > 0) return true;
            }
            return _inspector.IsParentFrozen(parentPid, live.StartTimeUtc);
        }

        // A NeverFreeze name in a folder only administrators can write to is not frozen, even before its
        // signature is checked: freezing a Windows service host for the time a check takes is not harmless.
        private bool ShouldFreezeBeforeIdentifying(ProcessSnapshot live) => !_core.IsNeverFreezeImage(live.ImagePath);

        /// <summary>
        /// Frozen from the moment it is seen until the decision (thawed again if it may go on): identifying a
        /// program means hashing and checking its file, which takes seconds for a padded 1 GB exe.
        /// </summary>
        internal bool ShouldHoldWhileIdentifying(SecurityEvent e, ProcessSnapshot live)
        {
            if (!ShouldFreezeBeforeIdentifying(live)) return false;
            return e switch
            {
                DecoyOpened => true,
                // Held by a real file's oplock: unless it is (by name) the file's own application, which must not wait.
                GuardedFileOpened { Held: true } g => !g.Spec.Owners.Any(o => string.Equals(o.ExeName, ExeNameOf(live.ImagePath), StringComparison.OrdinalIgnoreCase)),
                // Not held, because its application is open: the reader is reading already.
                GuardedFileOpened => MayBeThief(e, live),
                // A program from a folder the user can write to, with the exe name of a guarded file's application
                // (chrome.exe, Discord.exe...): its start let go of that application's files at once, so it waits
                // until it is identified; an impostor gets the files held again (NoteImpostor) before it runs on.
                // Other starts are never held: starting a program has no consequence (0.3.0).
                ProcessStarted => PathRules.IsUserWritable(live.ImagePath) && _realFiles.OwnerSpecs(ExeNameOf(live.ImagePath)).Count > 0,
                _ => false,
            };
        }

        /// <summary>
        /// Whether a program must stop before it is identified. One FABX already identified: only if it would be frozen for this open (a backup
        /// that opens a hundred guarded files is stopped once, until FABX knows it). One it does not know: if it is in a folder the
        /// user can write to, or runs scripts. The rest is what an administrator installed (the open application itself, an antivirus, a
        /// backup service): identified first, as a thief needs administrator rights to be there.
        /// </summary>
        private bool MayBeThief(SecurityEvent e, ProcessSnapshot live)
        {
            lock (_gate)
                if (_known.IdentityOf((live.Pid, live.StartTimeUtc)) is { } known)
                    return _decisions.Decide(e, known, _state, DateTime.UtcNow).Verdict == Verdict.Freeze;
            var exe = ExeNameOf(live.ImagePath);
            return live.ImagePath.Length > 0
                && (PathRules.IsUserWritable(live.ImagePath) || _config.ScriptHosts.Any(s => string.Equals(s, exe, StringComparison.OrdinalIgnoreCase)));
        }

        internal bool IsNeverFreeze(ProcessIdentity who) =>
            _config.NeverFreeze.Any(m => ProcessRules.Matches(m, who)) || _core.IsNeverFreezeImage(who.ImagePath);

        // Never FABX, explorer (the user opening a browser from the desktop) or another process that is never frozen;
        // and only the parent that is still the same process (its PID was not reused).
        internal bool CanFreezeParent(ProcessIdentity parent) =>
            parent.Pid != OwnPid && parent.Pid > 4 && !IsNeverFreeze(parent) && _inspector.InScope(parent.Pid)
            && ProcessIdentity.Peek(parent.Pid) is { } live && (live.StartTimeUtc - parent.StartTimeUtc).Duration() <= SameStartTolerance;
    }
}
