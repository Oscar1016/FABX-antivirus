using System;
using System.Collections.Generic;
using System.Linq;
using Fabx.Core.Analysis;
using Fabx.Core.Engine;
using Fabx.Core.State;

namespace Fabx.Ui
{
    /// <summary>
    /// The alarm's explanation, in plain words: why the program was frozen and what it was after (known at once), and what else it is made for
    /// (after its file has been read, see <see cref="ProgramReader"/>). It only says what is known: a file that is packed or gone is said to be.
    /// </summary>
    public static class ThiefStory
    {
        // The labels of the configuration are Spanish; how one starts says what kind of thing it is. In order: the first that fits.
        private static readonly (string Start, Func<Texts, string> Meaning)[] Kinds =
        {
            ("contraseñas.txt", t => t.WantedNote),
            ("contraseñas", t => t.WantedPasswords),
            ("clave", t => t.WantedKey),
            ("cookies", t => t.WantedCookies),
            ("tarjetas", t => t.WantedCards),
            ("cartera", t => t.WantedWallet),
            ("sesión", t => t.WantedSession),
            ("cuentas", t => t.WantedAccounts),
            ("autorización", t => t.WantedAccounts),
            ("servidores", t => t.WantedServers),
        };

        /// <summary>What FABX saw it do, and why that is not normal.</summary>
        public static string Why(FrozenGroupView g, Texts t)
        {
            var label = Fmt.Visible(g.ResourceLabel ?? "");
            return g.Kind switch
            {
                FreezeKind.Decoy when label.Length > 0 => t.WhyDecoy(label),
                FreezeKind.GuardedFile when label.Length > 0 => t.WhyGuardedFile(label),
                FreezeKind.BrowserDebug => t.BrowserDebug(Fmt.FileName(g.Launcher?.ImagePath), Fmt.FileName(g.Culprit?.ImagePath)),
                FreezeKind.QuarantinedChild => t.QuarantinedChild(Fmt.FileName(g.Parent?.ImagePath), Fmt.FileName(g.Culprit?.ImagePath)),
                FreezeKind.AdminRun => "",
                _ => Fmt.Sentence(Fmt.Visible(t.Reason(g.Code, g.Args, g.Reason))),
            };
        }

        /// <summary>What the thing it went for is good for; empty when it is not known.</summary>
        public static string Wanted(FrozenGroupView g, Texts t)
        {
            if (g.Kind == FreezeKind.BrowserDebug) return t.WantedCookies;
            var label = g.ResourceLabel ?? "";
            return Kinds.Where(kind => label.StartsWith(kind.Start, StringComparison.OrdinalIgnoreCase)).Select(kind => kind.Meaning(t)).FirstOrDefault() ?? "";
        }

        /// <summary>What was found in its file, one thing per line, the most telling first. Never empty.</summary>
        public static IReadOnlyList<string> Inside(ProgramReport report, Texts t)
        {
            var lines = new List<string>();
            switch (report.Outcome)
            {
                case ReadOutcome.Missing: lines.Add(t.InsideMissing); break;
                case ReadOutcome.NotReadable: lines.Add(t.InsideNotReadable); break;
                case ReadOutcome.Changed: lines.Add(t.InsideChanged); break;
                case ReadOutcome.UnknownScript: lines.Add(t.InsideUnknownScript); break;
                default:
                    lines.AddRange(report.Traits.Select(trait => Fmt.Visible(t.IsSpanish ? trait.Es : trait.En)));
                    if (report.Hidden) lines.Add(t.InsideHidden);
                    if (report.PaddingBytes >= MinPadding) lines.Add(t.InsidePadded(report.PaddingBytes / (1024 * 1024)));
                    if (lines.Count == 0) lines.Add(t.InsideNothing);
                    break;
            }
            if (report.FromSite is { } site) lines.Add(t.InsideFrom(Fmt.Visible(site)));
            return lines;
        }

        private const long MinPadding = 50L * 1024 * 1024;
    }
}
