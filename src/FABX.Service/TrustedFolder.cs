using System;
using System.Diagnostics;
using System.IO;
using Fabx.Core.Ipc;
using Fabx.Core.Localization;

namespace Fabx.Service
{
    /// <summary>
    /// The folder FABX's own programs (tray, approval helper, service) run from. It counts only while nobody but administrators can
    /// write there (a check that is reused for 30 s, because it walks the whole folder). A test's folder (<c>--trusted-clients</c>)
    /// is taken as it is.
    /// </summary>
    internal sealed class TrustedFolder
    {
        /// <summary>How long a check of the folder is reused.</summary>
        private static readonly TimeSpan FolderCheckLife = TimeSpan.FromSeconds(30);

        private readonly string _folder;
        private readonly bool _checkAccess;
        private readonly Action<ReasonText>? _report;
        private readonly object _gate = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();   // monotonic: a changed system clock never keeps an old check alive
        private TimeSpan? _checkedAt;
        private bool _safe;
        private bool _said;

        private TrustedFolder(string folder, bool checkAccess, Action<ReasonText>? report)
        {
            // Windows reports image paths with long names: a folder given with 8.3 names would never match.
            _folder = FolderAccess.LongPath(Path.GetFullPath(folder)).TrimEnd('\\', '/');
            _checkAccess = checkAccess;
            _report = report;
        }

        /// <summary>The folder of the running service: it must be writable by administrators only, and if it is not, it is said once.</summary>
        public static TrustedFolder OfService(string? directory = null, Action<ReasonText>? report = null) =>
            new(directory ?? AppDomain.CurrentDomain.BaseDirectory, true, report);

        /// <summary>Tests only: the folder is trusted as it is.</summary>
        public static TrustedFolder OfTest(string directory) => new(directory, false, null);

        public PeerLevel Level(PeerInfo peer)
        {
            if (!_checkAccess) return Authorization.LevelOf(peer, _folder);
            lock (_gate)
            {
                var safe = IsSafeLocked();
                if (!safe && !_said)
                {
                    _said = true;
                    _report?.Invoke(Reasons.OnlyProgramFiles.With());
                }
                return safe ? Authorization.LevelOf(peer, _folder) : PeerLevel.Refused;
            }
        }

        /// <summary>One of FABX's own programs, in a folder that is safe. The name and folder test goes first: it is cheap.</summary>
        public bool IsOwnProgram(string? imagePath)
        {
            if (!Authorization.IsOwnProgram(imagePath, _folder)) return false;
            if (!_checkAccess) return true;
            lock (_gate) return IsSafeLocked();
        }

        private bool IsSafeLocked()
        {
            if (_checkedAt is not { } at || _clock.Elapsed - at > FolderCheckLife)
            {
                _safe = FolderAccess.OnlyAdminsCanWrite(_folder);
                _checkedAt = _clock.Elapsed;
            }
            return _safe;
        }
    }
}
