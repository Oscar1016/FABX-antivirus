using System.Collections.Generic;
using Fabx.Core.Engine;

namespace Fabx.Ui
{
    /// <summary>What the toast for "a program is without internet" shows (diseno 5.4).</summary>
    public sealed record NoticeView(string NoticeId, string ProgramName, string Text, string Details, IReadOnlyList<ViewAction> Actions)
    {
        public static NoticeView From(NetworkNoticeView n, Texts t)
        {
            var name = Fmt.FileName(n.ImagePath);
            var actions = new List<ViewAction>();
            string text;
            if (n.Enforced)
            {
                text = t.NetworkNotice(name);
                if (n.ProgramApprovable) actions.Add(new ViewAction(Ui.Actions.AllowInternet, t.AllowInternet, NeedsUac: true));
                if (n.FolderApprovable) actions.Add(new ViewAction(Ui.Actions.AllowFolder, t.AllowFolderAlways, NeedsUac: true));
                actions.Add(new ViewAction(Ui.Actions.KeepBlocked, t.KeepBlocked, NeedsUac: false));
            }
            else
            {
                // The firewall does not apply the rule: nothing is blocked, so there is nothing to allow or keep.
                text = t.NetworkNotEnforced(name);
                if (!string.IsNullOrWhiteSpace(n.Reason)) text += " " + Fmt.Visible(n.Reason);
            }
            actions.Add(new ViewAction(Ui.Actions.Close, t.CloseProgram, NeedsUac: false));
            var details = Fmt.OrDash(n.ImagePath) + "\r\n" + t.LabelSigner + ": " + Fmt.Signer(n.Signer, n.SignatureState, n.ImagePath, t)
                + (string.IsNullOrWhiteSpace(n.Reason) ? "" : "\r\n" + t.ReasonLabel + ": " + Fmt.Visible(n.Reason));
            return new NoticeView(n.Id, name, text, details, actions);
        }
    }
}
