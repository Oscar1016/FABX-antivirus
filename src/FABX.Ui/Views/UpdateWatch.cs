using System;
using System.Text.RegularExpressions;

namespace Fabx.Ui
{
    public enum UpdateStage { None, Available, Downloading, Installing, Failed }

    public enum UpdateFailure { None, Download, Unsigned, Mismatch, Install }

    /// <summary>
    /// What the tray knows about new versions: when to look for one, whether there is one and how its installation goes. It neither
    /// connects nor shows anything, so it can be tested. Use it from the UI thread.
    /// </summary>
    public sealed class UpdateWatch
    {
        /// <summary>After signing in there is enough going on: the first look waits.</summary>
        public static readonly TimeSpan FirstLook = TimeSpan.FromMinutes(2);
        public static readonly TimeSpan BetweenLooks = TimeSpan.FromHours(24);
        /// <summary>No connection, or an answer that is not a version: sooner than a day.</summary>
        public static readonly TimeSpan AfterAFailure = TimeSpan.FromHours(1);
        /// <summary>A PC that stays on for weeks hears again about a version it did not install.</summary>
        public static readonly TimeSpan BetweenNotices = TimeSpan.FromDays(7);

        private readonly Version? _installed;
        private DateTime _nextLookUtc;
        private Version? _noticed;
        private DateTime _noticedUtc;

        public UpdateWatch(string installed, DateTime nowUtc)
        {
            _installed = Parse(installed);
            _nextLookUtc = nowUtc + FirstLook;
        }

        /// <summary>The newer version there is, if any.</summary>
        public Version? Newer { get; private set; }
        public UpdateStage Stage { get; private set; }
        public int Percent { get; private set; }
        public UpdateFailure Failure { get; private set; }
        /// <summary>What Windows Installer answered (<see cref="UpdateFailure.Install"/>).</summary>
        public int Code { get; private set; }

        private bool Busy => Stage is UpdateStage.Downloading or UpdateStage.Installing;

        /// <summary>
        /// Whether to look now (and then not again for a while). Never when the user turned the notices off or the service cannot say so:
        /// then what was known is forgotten too.
        /// </summary>
        public bool ShouldLook(DateTime nowUtc, bool allowed)
        {
            if (_installed is null || Busy) return false;
            if (!allowed) return false;
            // The clock may have been set back.
            if (nowUtc < _nextLookUtc && _nextLookUtc - nowUtc <= BetweenLooks) return false;
            _nextLookUtc = nowUtc + AfterAFailure;
            return true;
        }

        /// <summary>The answer to a look (null: none came). True when the user should be told.</summary>
        public bool Answered(Version? latest, DateTime nowUtc)
        {
            if (latest is null || _installed is null || Busy) return false;
            _nextLookUtc = nowUtc + BetweenLooks;
            if (latest <= _installed) { Forget(); return false; }
            if (Newer != latest || Stage == UpdateStage.None) { Newer = latest; Stage = UpdateStage.Available; }
            if (_noticed == latest && nowUtc - _noticedUtc < BetweenNotices && nowUtc >= _noticedUtc) return false;
            (_noticed, _noticedUtc) = (latest, nowUtc);
            return true;
        }

        /// <summary>The user does not want to hear about new versions (one that is being installed goes on).</summary>
        public void Forget()
        {
            if (Busy) return;
            Newer = null;
            Stage = UpdateStage.None;
            Failure = UpdateFailure.None;
        }

        /// <summary>The user pressed "Actualizar": the version to install, or null when there is none or it is already on its way.</summary>
        public Version? Begin()
        {
            if (Newer is null || Busy) return null;
            Stage = UpdateStage.Downloading;
            Percent = 0;
            Failure = UpdateFailure.None;
            return Newer;
        }

        public void Downloaded(int percent) { if (Stage == UpdateStage.Downloading) Percent = Math.Max(0, Math.Min(100, percent)); }

        public void Installing() { if (Stage == UpdateStage.Downloading) Stage = UpdateStage.Installing; }

        public void Failed(UpdateFailure failure, int code = 0)
        {
            if (!Busy) return;
            Stage = UpdateStage.Failed;
            Failure = failure;
            Code = code;
        }

        /// <summary>The user said no to Windows: the version is still there to install.</summary>
        public void Cancelled() { if (Busy) Stage = UpdateStage.Available; }

        /// <summary>"0.6.0" (or "0.6.0-x", "0.6.0+x"); null when it is not three numbers.</summary>
        public static Version? Parse(string? text)
        {
            var match = Regex.Match(text ?? "", @"\A([0-9]{1,5})\.([0-9]{1,5})\.([0-9]{1,5})(?:[-+].*)?\z");
            return match.Success ? new Version(int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value), int.Parse(match.Groups[3].Value)) : null;
        }
    }

    /// <summary>The strip of the main window about a new version: what it says and its button (none while there is nothing to press).</summary>
    public sealed record UpdateView(UpdateStage Stage, string Text, string? ActionText)
    {
        public static UpdateView? From(UpdateWatch watch, Texts t)
        {
            if (watch.Newer is not { } newer) return null;
            var version = newer.ToString(3);
            return watch.Stage switch
            {
                UpdateStage.Available => new UpdateView(watch.Stage, t.UpdateAvailable(version), t.UpdateNow),
                UpdateStage.Downloading => new UpdateView(watch.Stage, t.UpdateDownloading(version, watch.Percent), null),
                UpdateStage.Installing => new UpdateView(watch.Stage, t.UpdateInstalling(version), null),
                UpdateStage.Failed => new UpdateView(watch.Stage, watch.Failure switch
                {
                    UpdateFailure.Download => t.UpdateFailedDownload,
                    UpdateFailure.Unsigned => t.UpdateFailedUnsigned,
                    UpdateFailure.Mismatch => t.UpdateFailedMismatch,
                    _ => t.UpdateFailedInstall(watch.Code),
                }, t.UpdateRetry),
                _ => null,
            };
        }
    }
}
