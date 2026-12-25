using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Fabx.Ui;

namespace Fabx.Tray
{
    /// <summary>The published version could not be fetched as it was published.</summary>
    internal sealed class UpdateException : Exception
    {
        public UpdateException(UpdateFailure failure, string message, Exception? inner = null) : base(message, inner) => Failure = failure;
        public UpdateFailure Failure { get; }
    }

    /// <summary>
    /// The only code of FABX that connects to the internet, and only in the tray (never the service nor the elevated helper). It asks GitHub
    /// which is the latest published version and, when the user presses "Actualizar", downloads its installer from the same place a
    /// person would. It sends nothing about the PC or the user: GitHub sees an address and the word FABX.
    /// </summary>
    internal sealed class UpdateSource
    {
        private const int MaxRedirects = 5;
        private const int MaxSmallBytes = 64 * 1024;
        internal const long MaxPackageBytes = 200L * 1024 * 1024;
        private const int TimeoutMs = 20_000;
        private const string FolderPrefix = "FABX-update-";

        private readonly Uri _site;
        private readonly Func<Uri, bool> _trusted;
        private readonly IReadOnlyList<string> _keys;

        public UpdateSource() : this(new Uri("https://github.com/Oscar1016/FABX-antivirus/"), IsGitHub, ReleaseSignature.Keys) { }

        /// <summary>Tests: another site and another key.</summary>
        internal UpdateSource(Uri site, Func<Uri, bool> trusted, IReadOnlyList<string> keys) { _site = site; _trusted = trusted; _keys = keys; }

        /// <summary>GitHub over https, and the servers it keeps the published files on: no answer can send FABX anywhere else.</summary>
        internal static bool IsGitHub(Uri address) =>
            address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort && address.UserInfo.Length == 0
            && (address.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || address.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The latest published version, or null when it cannot be told. "releases/latest" answers with the address of that version
        /// ("…/releases/tag/v0.6.0"): only that address is read, no page is downloaded.
        /// </summary>
        public Version? Latest()
        {
            try
            {
                var asked = new Uri(_site, "releases/latest");
                using var response = Ask(asked, "HEAD", CancellationToken.None);
                return (int)response.StatusCode is >= 300 and < 400 && response.Headers[HttpResponseHeader.Location] is { } location
                    && Uri.TryCreate(asked, location, out var address) ? VersionIn(address) : null;
            }
            catch (Exception e) when (e is WebException or IOException or InvalidOperationException or NotSupportedException or UriFormatException) { return null; }
        }

        private Version? VersionIn(Uri address)
        {
            var start = new Uri(_site, "releases/tag/v").AbsoluteUri;
            return address.AbsoluteUri.StartsWith(start, StringComparison.OrdinalIgnoreCase) ? UpdateWatch.Parse(address.AbsoluteUri.Substring(start.Length)) : null;
        }

        /// <summary>
        /// Downloads the installer of <paramref name="version"/> in one language ("es" or "en") and checks it against the published
        /// SHA256SUMS.txt, once that list is known to be FABX's (<see cref="ReleaseSignature"/>). What it returns stays open, so nobody can change it before Windows Installer has read it.
        /// </summary>
        /// <exception cref="UpdateException">It could not be downloaded, or it is not the published file.</exception>
        /// <exception cref="OperationCanceledException">The tray is leaving.</exception>
        public UpdatePackage Download(Version version, string language, Action<int> percent, CancellationToken cancel)
        {
            var name = $"FABX-{version.ToString(3)}-x64-{language}.msi";
            var from = new Uri(_site, $"releases/download/v{version.ToString(3)}/");
            string? folder = null;
            try
            {
                var signed = Small(new Uri(from, "SHA256SUMS.txt"));
                string signature;
                try { signature = Encoding.ASCII.GetString(Small(new Uri(from, ReleaseSignature.FileName))); }
                catch (WebException e) when (e.Response is HttpWebResponse { StatusCode: HttpStatusCode.NotFound }) { signature = ""; }   // published without one
                if (!ReleaseSignature.IsValid(signed, signature, _keys)) throw new UpdateException(UpdateFailure.Unsigned, "SHA256SUMS.txt is not signed by FABX");
                // An old list, signed in its day, does not name the files of this version.
                if (HashOf(Encoding.ASCII.GetString(signed), name) is not { } expected) throw new UpdateException(UpdateFailure.Mismatch, "SHA256SUMS.txt does not list " + name);

                folder = Path.Combine(Path.GetTempPath(), FolderPrefix + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                var path = Path.Combine(folder, name);
                using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    Fetch(new Uri(from, name), file, MaxPackageBytes, percent, cancel);

                // Opened again so that others can read it but nobody can write, rename or delete it, and only then hashed.
                var open = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                try
                {
                    using var sha = SHA256.Create();
                    var actual = BitConverter.ToString(sha.ComputeHash(open)).Replace("-", "");
                    if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)) throw new UpdateException(UpdateFailure.Mismatch, name + " is not the published file");
                    return new UpdatePackage(path, open);
                }
                catch { open.Dispose(); throw; }
            }
            catch (Exception e)
            {
                if (folder is not null) TryDelete(folder);   // nothing of it stays
                if (e is UpdateException) throw;
                cancel.ThrowIfCancellationRequested();
                if (e is WebException or IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or UriFormatException)
                    throw new UpdateException(UpdateFailure.Download, e.Message, e);
                throw;
            }

            byte[] Small(Uri address)
            {
                using var memory = new MemoryStream();
                Fetch(address, memory, MaxSmallBytes, _ => { }, cancel);
                return memory.ToArray();
            }
        }

        /// <summary>The hash of this file in a SHA256SUMS.txt ("hash  name" per line); null when it is not there exactly once.</summary>
        internal static string? HashOf(string sums, string fileName)
        {
            var found = Regex.Matches(sums, @"^([0-9a-fA-F]{64}) [ *]" + Regex.Escape(fileName) + @"\r?$", RegexOptions.Multiline);
            return found.Count == 1 ? found[0].Groups[1].Value : null;
        }

        private void Fetch(Uri address, Stream to, long most, Action<int> percent, CancellationToken cancel)
        {
            for (var hop = 0; hop <= MaxRedirects; hop++)
            {
                cancel.ThrowIfCancellationRequested();
                using var response = Ask(address, "GET", cancel, out var stop);
                using (stop)
                {
                    if ((int)response.StatusCode is >= 300 and < 400)
                    {
                        address = new Uri(address, response.Headers[HttpResponseHeader.Location] ?? throw new IOException("a redirection to nowhere"));
                        continue;
                    }
                    if (response.StatusCode != HttpStatusCode.OK) throw new IOException("the server answered " + (int)response.StatusCode);
                    var length = response.ContentLength;
                    if (length > most) throw new IOException("the file is too big");
                    using var from = response.GetResponseStream() ?? throw new IOException("an empty answer");
                    var buffer = new byte[64 * 1024];
                    long done = 0;
                    int read, shown = -1;
                    while ((read = from.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        cancel.ThrowIfCancellationRequested();
                        done += read;
                        if (done > most) throw new IOException("the file is too big");
                        to.Write(buffer, 0, read);
                        var now = length > 0 ? (int)(done * 100 / length) : 0;
                        if (now != shown) percent(shown = now);
                    }
                    if (length >= 0 && done != length) throw new IOException("the download was cut short");
                    return;
                }
            }
            throw new IOException("too many redirections");
        }

        private HttpWebResponse Ask(Uri address, string method, CancellationToken cancel)
        {
            var response = Ask(address, method, cancel, out var stop);
            stop.Dispose();
            return response;
        }

        /// <summary>GitHub drops a connection now and then before it answers: asked again a moment later, it does.</summary>
        internal static readonly TimeSpan[] RetryAfter = { TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(2) };

        private HttpWebResponse Ask(Uri address, string method, CancellationToken cancel, out CancellationTokenRegistration stop)
        {
            foreach (var wait in RetryAfter)
            {
                try { return AskOnce(address, method, cancel, out stop); }
                catch (WebException e) when (e.Status is WebExceptionStatus.ConnectionClosed or WebExceptionStatus.ReceiveFailure or WebExceptionStatus.SendFailure or WebExceptionStatus.KeepAliveFailure
                    && !cancel.IsCancellationRequested)
                {
                    cancel.WaitHandle.WaitOne(wait);
                    cancel.ThrowIfCancellationRequested();
                }
            }
            return AskOnce(address, method, cancel, out stop);
        }

        private HttpWebResponse AskOnce(Uri address, string method, CancellationToken cancel, out CancellationTokenRegistration stop)
        {
            if (!_trusted(address)) throw new IOException("not an address of FABX's releases: " + address.Host);
            var request = (HttpWebRequest)WebRequest.Create(address);
            request.Method = method;
            request.UserAgent = "FABX";
            request.AllowAutoRedirect = false;   // each new address is checked first
            request.KeepAlive = false;
            request.Timeout = request.ReadWriteTimeout = TimeoutMs;
            request.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
            stop = cancel.Register(request.Abort);
            try { return (HttpWebResponse)request.GetResponse(); }
            catch { stop.Dispose(); throw; }
        }

        /// <summary>Deletes the installers of earlier updates (the tray is closed in the middle of its own, so the next one does it).</summary>
        public static void DeleteOldDownloads()
        {
            try
            {
                foreach (var folder in Directory.GetDirectories(Path.GetTempPath(), FolderPrefix + "*")) TryDelete(folder);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        internal static void TryDelete(string folder)
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // still in use: another time
        }
    }

    /// <summary>A downloaded and checked installer. While it is held nobody can change it; disposing it deletes it.</summary>
    internal sealed class UpdatePackage : IDisposable
    {
        private readonly FileStream _open;
        public UpdatePackage(string path, FileStream open) { Path = path; _open = open; }
        public string Path { get; }

        public void Dispose()
        {
            _open.Dispose();
            UpdateSource.TryDelete(System.IO.Path.GetDirectoryName(Path)!);
        }
    }
}
