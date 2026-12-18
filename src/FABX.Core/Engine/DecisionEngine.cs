using System;
using System.Linq;
using Fabx.Core.Config;
using Fabx.Core.Identity;
using Fabx.Core.Rules;
using Fabx.Core.State;

namespace Fabx.Core.Engine
{
    /// <summary>
    /// The design's rules (docs/diseno.md §5), with no side effects: given an event, who did it and the
    /// saved state, say what to do. The first rule that applies wins.
    /// </summary>
    public sealed class DecisionEngine
    {
        /// <summary>Approval resource: this program may open browsers for remote debugging (developer tools).</summary>
        public const string BrowserDebuggingResource = "browser-debugging";

        private readonly FabxConfig _config;
        private readonly int _ownPid;

        private readonly Func<string, bool>? _isOwnProgram;

        /// <param name="isOwnProgram">True for FABX's own programs in its protected folder: their start is never judged (they are unsigned and the helper runs elevated).</param>
        public DecisionEngine(FabxConfig config, int ownPid, Func<string, bool>? isOwnProgram = null)
        {
            _config = config;
            _ownPid = ownPid;
            _isOwnProgram = isOwnProgram;
        }

        private bool IsOwnProgram(string imagePath)
        {
            if (_isOwnProgram is null) return false;
            try { return _isOwnProgram(imagePath); }
            catch (Exception) { return false; }   // a failed folder check must never break a decision
        }

        /// <summary>
        /// A program that is not validly signed, or one that runs or copies whatever it is told (an interpreter or a copy
        /// tool, signed or not): when it touches a secret it is frozen. A validly signed program that is not a script host
        /// only warns.
        /// </summary>
        public bool IsSuspect(ProcessIdentity who) =>
            who.Signature.State != SignatureState.Valid || ProcessRules.IsScriptHost(_config, who);

        private static string SignerOf(ProcessIdentity who) => string.IsNullOrEmpty(who.Signature.Signer) ? ProcessRules.ExeName(who) : who.Signature.Signer!;

        public Decision Decide(SecurityEvent e, ProcessIdentity who, FabxState state, DateTime nowUtc, bool parentQuarantined)
        {
            if (who.Pid == _ownPid) return new Decision(Verdict.Ignore, "FABX");

            var isStart = e is ProcessStarted;

            // System (also remote access over SMB) and processes without a readable path cannot be frozen.
            if (!isStart && (who.Pid <= 4 || string.IsNullOrEmpty(who.ImagePath)))
                return new Decision(Verdict.AlertOnly, $"un proceso del sistema o sin ruta legible (PID {who.Pid}) abrió: {What(e)}; no se puede congelar");
            if (_config.NeverFreeze.Any(m => ProcessRules.Matches(m, who)) || IsUnverifiedWindowsProcess(who))
                return isStart
                    ? new Decision(Verdict.Ignore, "proceso de Windows")
                    : new Decision(Verdict.AlertOnly, $"un proceso de Windows que nunca se congela abrió: {What(e)}");

            // Trusted readers (antivirus, indexer). They are validly signed, so their starts are ignored below.
            if (_config.LogOnly.Any(m => ProcessRules.Matches(m, who)))
                return isStart
                    ? new Decision(Verdict.Ignore, "programa de confianza")
                    : new Decision(Verdict.LogOnly, $"un programa de confianza abrió: {What(e)}");

            switch (e)
            {
                case DecoyOpened d:
                    if (d.Spec is not null && ProcessRules.IsDecoyOwner(d.Spec, who))
                        return new Decision(Verdict.LogOnly, "la aplicación real usa este cebo: se retira", RetireDecoy: true);
                    if (Approvals.IsApproved(state, ApprovalKind.Resource, who, d.Path)) return new Decision(Verdict.LogOnly, $"abrió un cebo (aprobado): {d.Label}");
                    if (IsSuspect(who)) return new Decision(Verdict.Freeze, $"abrió un cebo: {d.Label}");
                    return new Decision(Verdict.AlertOnly, $"un programa firmado ({SignerOf(who)}) abrió un cebo: {d.Label}; no se congela", SignedProgram: true);

                case GuardedFileOpened g:
                    if (ProcessRules.IsOwner(g.Spec, who)) return new Decision(Verdict.Ignore, "programa dueño del archivo");
                    if (Approvals.IsApproved(state, ApprovalKind.Resource, who, g.Path)) return new Decision(Verdict.LogOnly, $"leyó un archivo protegido (aprobado): {g.Spec.Label}");
                    if (IsSuspect(who)) return new Decision(Verdict.Freeze, $"leyó un archivo protegido: {g.Spec.Label}");
                    return new Decision(Verdict.AlertOnly, $"un programa firmado ({SignerOf(who)}) leyó {g.Spec.Label}; no se congela", SignedProgram: true);

                case ProcessStarted start:
                    return DecideStart(start, who, state, parentQuarantined);

                default:
                    return new Decision(Verdict.Ignore, "evento desconocido");
            }
        }

        private Decision DecideStart(ProcessStarted start, ProcessIdentity who, FabxState state, bool parentQuarantined)
        {
            // Alive but without a readable path: Windows' minimal processes (Registry, MemCompression...).
            if (string.IsNullOrEmpty(who.ImagePath)) return new Decision(Verdict.LogOnly, "proceso sin ruta legible");
            if (IsOwnProgram(who.ImagePath)) return new Decision(Verdict.Ignore, "programa de FABX");

            var isBrowser = ProcessRules.IsBrowser(_config, who);
            if (isBrowser && ProcessRules.IsBrowserDebugLaunch(_config, start.CommandLine))
            {
                const string reason = "navegador lanzado con depuración remota u oculto (técnica para robar cookies)";
                if (start.Parent is not null && Approvals.IsApproved(state, ApprovalKind.Resource, start.Parent, BrowserDebuggingResource))
                    return new Decision(Verdict.LogOnly, reason + " (aprobado)");
                // Launched by a program without internet, by one that is not validly signed or one that runs scripts, or by nobody we can name.
                if (parentQuarantined || start.Parent is null || IsSuspect(start.Parent))
                    return new Decision(Verdict.Freeze, reason, IncludeParent: true);
                return new Decision(Verdict.AlertOnly, reason + " (lo lanzó un programa firmado: no se congela)", SignedProgram: true);
            }
            if (parentQuarantined && ProcessRules.IsScriptHost(_config, who))
                return new Decision(Verdict.Freeze, "un programa sin internet lanzó un intérprete de comandos", QuarantinedChild: true);
            if (parentQuarantined && isBrowser)
                return new Decision(Verdict.Freeze, "un programa sin internet abrió el navegador", QuarantinedChild: true);
            if (who.Signature.State == SignatureState.Valid) return new Decision(Verdict.Ignore, "programa firmado");
            if (who.IsElevated)
                return new Decision(Verdict.LogOnly, "programa sin firma como administrador (lo permitiste en el aviso de Windows)");
            return new Decision(Verdict.Ignore, "programa sin firma");
        }

        // A NeverFreeze name in a folder only administrators can write to, whose signature could not be
        // verified: treated as the Windows process it almost certainly is (never frozen, alert only).
        private bool IsUnverifiedWindowsProcess(ProcessIdentity who)
        {
            if (who.Signature.State == SignatureState.Valid || !PathRules.IsProtectedWindowsPath(who.ImagePath)) return false;
            var exe = ProcessRules.ExeName(who);
            return _config.NeverFreeze.Any(m => string.Equals(m.ExeName, exe, StringComparison.OrdinalIgnoreCase));
        }

        private static string What(SecurityEvent e) => e switch
        {
            DecoyOpened d => "un cebo (" + d.Label + ")",
            GuardedFileOpened g => g.Spec.Label,
            _ => "",
        };
    }
}
