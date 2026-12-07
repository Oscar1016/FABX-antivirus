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
        private readonly FabxConfig _config;
        private readonly int _ownPid;

        public DecisionEngine(FabxConfig config, int ownPid)
        {
            _config = config;
            _ownPid = ownPid;
        }

        /// <summary>Layers 1 and 2 only alert for the first <see cref="FabxConfig.LearningDays"/> days.</summary>
        public static bool InLearning(FabxState state, FabxConfig config, DateTime nowUtc) =>
            nowUtc - state.InstalledUtc < TimeSpan.FromDays(config.LearningDays);

        public Decision Decide(SecurityEvent e, ProcessIdentity who, FabxState state, DateTime nowUtc, bool parentQuarantined)
        {
            if (who.Pid == _ownPid) return new Decision(Verdict.Ignore, "FABX");

            var isStart = e is ProcessStarted;
            if (_config.NeverFreeze.Any(m => ProcessRules.Matches(m, who)))
                return isStart
                    ? new Decision(Verdict.Ignore, "proceso de Windows")
                    : new Decision(Verdict.AlertOnly, $"un proceso de Windows que nunca se congela abrió: {What(e)}");

            // Trusted readers (antivirus, indexer). They are validly signed, so their starts are ignored below.
            if (_config.LogOnly.Any(m => ProcessRules.Matches(m, who)))
                return isStart
                    ? new Decision(Verdict.Ignore, "programa de confianza")
                    : new Decision(Verdict.LogOnly, $"un programa de confianza abrió: {What(e)}");

            var learning = InLearning(state, _config, nowUtc);
            switch (e)
            {
                case DecoyOpened d:
                    if (Approvals.IsApproved(state, ApprovalKind.Resource, who, d.Path)) return new Decision(Verdict.LogOnly, $"abrió un cebo (aprobado): {d.Label}");
                    if (learning) return new Decision(Verdict.AlertOnly, $"abrió un cebo (periodo de aprendizaje, solo aviso): {d.Label}");
                    return new Decision(Verdict.Freeze, $"abrió un cebo: {d.Label}");

                case GuardedFileOpened g:
                    if (ProcessRules.IsOwner(g.Spec, who)) return new Decision(Verdict.Ignore, "programa dueño del archivo");
                    if (Approvals.IsApproved(state, ApprovalKind.Resource, who, g.Path)) return new Decision(Verdict.LogOnly, $"leyó un archivo protegido (aprobado): {g.Spec.Label}");
                    if (learning) return new Decision(Verdict.AlertOnly, $"leyó un archivo protegido (periodo de aprendizaje, solo aviso): {g.Spec.Label}");
                    return new Decision(Verdict.Freeze, $"leyó un archivo protegido: {g.Spec.Label}");

                case ProcessStarted:
                    return DecideStart(who, state, parentQuarantined);

                default:
                    return new Decision(Verdict.Ignore, "evento desconocido");
            }
        }

        private Decision DecideStart(ProcessIdentity who, FabxState state, bool parentQuarantined)
        {
            // Alive but without a readable path: Windows' minimal processes (Registry, MemCompression...).
            if (string.IsNullOrEmpty(who.ImagePath)) return new Decision(Verdict.LogOnly, "proceso sin ruta legible");
            if (parentQuarantined && ProcessRules.IsScriptHost(_config, who))
                return new Decision(Verdict.Freeze, "un programa sin internet lanzó un intérprete de comandos");
            if (who.Signature.State == SignatureState.Valid) return new Decision(Verdict.Ignore, "programa firmado");
            if (who.IsElevated && !Approvals.IsApproved(state, ApprovalKind.AdminRun, who, null))
                return new Decision(Verdict.FreezeAndWarnAdmin, "un programa sin firma se ejecutó como administrador");
            if (PathRules.IsUserWritable(who.ImagePath) && !Approvals.IsApproved(state, ApprovalKind.Network, who, null))
                return new Decision(Verdict.QuarantineNetwork, "programa nuevo sin firma: sin internet hasta que lo apruebes");
            return new Decision(Verdict.Ignore, "programa sin firma en una carpeta protegida o aprobado");
        }

        private static string What(SecurityEvent e) => e switch
        {
            DecoyOpened d => "un cebo (" + d.Label + ")",
            GuardedFileOpened g => g.Spec.Label,
            _ => "",
        };
    }
}
