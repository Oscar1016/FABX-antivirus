using System.Collections.Generic;
using System.Linq;
using Fabx.Core.Engine;
using Fabx.Core.State;

namespace Fabx.Ui
{
    /// <summary>What the elevated helper's confirmation window shows: who, from where, and what saying yes means.</summary>
    public sealed record ConfirmView(string Title, string ProgramName, string ImagePath, string Signer, string Sha256, string Consequence, string YesText)
    {
        /// <summary>Who it is about, one fact per row; what is not known is left out.</summary>
        public IReadOnlyList<Cell[]> Facts(Texts t) => new[]
        {
            FreezeAlertView.Fact(t.LabelProgram, ProgramName), FreezeAlertView.Fact(t.LabelPath, ImagePath),
            FreezeAlertView.Fact(t.LabelSigner, Signer), FreezeAlertView.Fact(t.LabelHash, Sha256),
        }.Where(fact => fact[1].Text.Length > 0).ToList();

        /// <summary>"Devolver internet" to a program that is closed (nothing is known of its signature any more).</summary>
        public static ConfirmView ForNetwork(BlockedProgramView b, Texts t) =>
            new(t.ConfirmNetworkTitle, Fmt.FileName(b.ImagePath), Fmt.OrDash(b.ImagePath), "", Fmt.Visible(b.Sha256), t.ConsequenceNetwork, t.YesReturnNetwork);

        /// <summary>The program the confirmation is about (and the one the service is told about): the launcher of a browser driven through debugging, else the culprit.</summary>
        internal static MemberView SubjectOf(FrozenGroupView g) =>
            g.Kind == FreezeKind.BrowserDebug && g.Launcher != null ? g.Launcher : g.Culprit ?? new MemberView();

        public static ConfirmView ForRelease(FrozenGroupView g, Texts t)
        {
            var subject = SubjectOf(g);
            var name = Fmt.FileName(subject.ImagePath);
            string title, consequence, yes;
            // One text per kind, each saying exactly what FabxEngine.Release does for it.
            switch (g.Kind)
            {
                case FreezeKind.AdminRun:
                    // Each sentence only when it is true: it is remembered only if the service can.
                    title = t.ConfirmAdminTitle; yes = t.YesTrust;
                    consequence = t.AdminWarning + " " + (g.CanRemember ? t.ConsequenceAdmin : t.ConsequenceAdminNotRemembered);
                    break;
                case FreezeKind.BrowserDebug:
                    title = t.ConfirmReleaseTitle; yes = t.YesRelease;
                    consequence = g.Launcher == null ? t.ConsequenceBrowserNoLauncher(name)
                        : g.CanRemember ? t.ConsequenceBrowser(name, Fmt.FileName(g.Culprit?.ImagePath)) : t.ConsequenceBrowserNotRemembered(name, Fmt.FileName(g.Culprit?.ImagePath));
                    break;
                case FreezeKind.QuarantinedChild:
                    title = t.ConfirmReleaseTitle; yes = t.YesRelease;
                    consequence = t.ConsequenceQuarantinedChild(name, g.Parent == null ? t.AProgramWithoutInternet : Fmt.FileName(g.Parent.ImagePath))
                        + (g.Members.Count + g.OmittedMembers > 1 ? " " + t.ConsequenceShells(g.Members.Count + g.OmittedMembers) : "");
                    break;
                case FreezeKind.Decoy:
                    title = t.ConfirmReleaseTitle; consequence = t.ConsequenceDecoy; yes = t.YesRelease;
                    break;
                case FreezeKind.GuardedFile:
                    title = t.ConfirmReleaseTitle; consequence = g.CanRemember ? t.ConsequenceGuardedFile : t.ConsequenceGuardedFileNotRemembered; yes = t.YesRelease;
                    break;
                default:
                    title = t.ConfirmReleaseTitle; consequence = t.ConsequenceOther; yes = t.YesRelease;
                    break;
            }
            return new ConfirmView(title, name, Fmt.OrDash(subject.ImagePath), Fmt.Signer(subject, t), Fmt.OrDash(subject.Sha256), consequence, yes);
        }

    }
}
