using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Fabx.Tray;
using Xunit;

namespace Fabx.Ui.Tests
{
    /// <summary>The download of a new version against a server of this test on this PC: nothing here connects to the internet.</summary>
    public class UpdateSourceTests
    {
        private static readonly Version Next = new(0, 7, 0);
        private const string Name = "FABX-0.7.0-x64-es.msi";
        private const string Files = "/repo/releases/download/v0.7.0/";
        private static readonly byte[] Package = Enumerable.Range(0, 300_000).Select(i => (byte)(i * 7)).ToArray();

        private static string Sha(byte[] bytes) { using var sha = SHA256.Create(); return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        private static string[] Downloads() => Directory.GetDirectories(Path.GetTempPath(), "FABX-update-*");

        // FABX's key in these tests, and somebody else's.
        private static readonly ECDsa Ours = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private static readonly ECDsa Theirs = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private static string PublicOf(ECDsa key) { var q = key.ExportParameters(false).Q; return Convert.ToBase64String(q.X.Concat(q.Y).ToArray()); }
        private static string Sign(string sums, ECDsa? key = null) => Convert.ToBase64String((key ?? Ours).SignData(Encoding.ASCII.GetBytes(sums), HashAlgorithmName.SHA256));

        /// <summary>A published 0.7.0 whose files come, as in GitHub, through a redirection.</summary>
        /// <param name="signature">Null: the right one.</param>
        private static Server Published(byte[]? package = null, string? sums = null, string? signature = null)
        {
            sums ??= $"{Sha(Package)}  {Name}\n{new string('a', 64)}  FABX-0.7.0-x64-en.msi\n";
            var server = new Server();
            server.Redirect("/repo/releases/latest", "/repo/releases/tag/v0.7.0");
            server.Redirect(Files + "SHA256SUMS.txt", "/store/sums");
            server.Redirect(Files + Name, "/store/msi");
            server.Redirect(Files + "SHA256SUMS.txt.sig", "/store/sig");
            server.Answer("/store/sums", Encoding.ASCII.GetBytes(sums));
            server.Answer("/store/sig", Encoding.ASCII.GetBytes((signature ?? Sign(sums)) + "\n"));
            server.Answer("/store/msi", package ?? Package);
            return server;
        }

        [Fact]
        public void The_latest_version_is_read_from_the_address_and_no_page_is_downloaded()
        {
            using var server = Published();
            Assert.Equal(Next, server.Source().Latest());
            var request = Assert.Single(server.Requests);
            Assert.StartsWith("HEAD /repo/releases/latest ", request);
            Assert.Contains("User-Agent: FABX\r\n", request);
            // Nothing else about the PC: no version, no language, no cookies.
            Assert.Equal(new[] { "Host", "User-Agent" }, Server.HeadersOf(request).Except(new[] { "Connection", "Pragma", "Cache-Control" }).OrderBy(h => h));
        }

        [Theory]
        [InlineData("/other/releases/tag/v9.9.9")]
        [InlineData("/repo/releases/tag/v9.9")]
        [InlineData("/repo/releases/tag/latest")]
        [InlineData("/repo/releases")]
        [InlineData("https://evil.example/repo/releases/tag/v9.9.9")]
        public void An_answer_that_is_not_a_version_of_FABX_is_no_answer(string location)
        {
            using var server = new Server();
            server.Redirect("/repo/releases/latest", location);
            Assert.Null(server.Source().Latest());
            Assert.Single(server.Requests);   // and nobody went there
        }

        [Fact]
        public void Without_a_server_there_is_no_answer()
        {
            Server gone;
            using (gone = new Server()) { }
            Assert.Null(gone.Source().Latest());
            using var error = new Server();   // answers 404 to everything
            Assert.Null(error.Source().Latest());
        }

        [Fact]
        public void The_installer_is_downloaded_checked_and_held_so_that_nobody_changes_it()
        {
            using var server = Published();
            var percents = new List<int>();
            string path;
            using (var package = server.Source().Download(Next, "es", percents.Add, CancellationToken.None))
            {
                path = package.Path;
                Assert.Equal(Name, Path.GetFileName(path));
                using (var read = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))   // as Windows Installer reads it
                    Assert.Equal(Package.Length, read.Length);
                Assert.Throws<IOException>(() => File.WriteAllText(path, "otro"));
                Assert.Throws<IOException>(() => File.Delete(path));
                Assert.Throws<IOException>(() => File.Move(path, path + ".x"));
                Assert.Throws<IOException>(() => Directory.Move(Path.GetDirectoryName(path)!, Path.GetDirectoryName(path) + "x"));
            }
            Assert.False(Directory.Exists(Path.GetDirectoryName(path)), "the download was left behind");
            Assert.Equal(100, percents.Last());
            Assert.Equal(percents.OrderBy(p => p).Distinct(), percents);
        }

        [Theory]
        [InlineData("changed")]
        [InlineData("not listed")]
        [InlineData("listed twice")]
        [InlineData("another name")]
        public void A_file_that_is_not_the_published_one_is_deleted(string how)
        {
            var before = Downloads();
            var good = Sha(Package);
            using var server = how switch
            {
                "changed" => Published(package: Enumerable.Reverse(Package).ToArray()),
                "not listed" => Published(sums: $"{good}  FABX-0.7.0-x64-en.msi\n"),
                "listed twice" => Published(sums: $"{new string('0', 64)}  {Name}\n{good}  {Name}\n"),
                _ => Published(sums: $"{good}  x{Name}\n{good}  {Name}.txt\n"),
            };
            var e = Assert.Throws<UpdateException>(() => server.Source().Download(Next, "es", _ => { }, CancellationToken.None));
            Assert.Equal(UpdateFailure.Mismatch, e.Failure);
            Assert.Equal(before, Downloads());
        }

        [Theory] // who takes over the GitHub account can publish a file and its hash, not FABX's signature
        [InlineData("none")]
        [InlineData("empty")]
        [InlineData("not base64")]
        [InlineData("somebody else's")]
        [InlineData("of another list")]
        [InlineData("cut")]
        public void A_version_without_the_signature_of_FABX_is_not_even_downloaded(string how)
        {
            var before = Downloads();
            var evil = Enumerable.Reverse(Package).ToArray();
            var sums = $"{Sha(evil)}  {Name}\n";
            using var server = Published(evil, sums, how switch
            {
                "empty" => "",
                "not base64" => "¡hola!",
                "somebody else's" => Sign(sums, Theirs),
                "of another list" => Sign($"{Sha(Package)}  {Name}\n"),
                "cut" => Sign(sums).Substring(0, 40),
                _ => null,
            });
            if (how == "none") server.Remove("/store/sig");
            var e = Assert.Throws<UpdateException>(() => server.Source().Download(Next, "es", _ => { }, CancellationToken.None));
            Assert.Equal(UpdateFailure.Unsigned, e.Failure);
            Assert.DoesNotContain(server.Requests, r => r.Contains("/store/msi"));
            Assert.Equal(before, Downloads());
        }

        [Fact] // an old list keeps its good signature: it does not name the new version
        public void The_signed_list_of_an_old_version_does_not_pass_for_a_new_one()
        {
            using var server = Published(sums: $"{Sha(Package)}  FABX-0.6.0-x64-es.msi\n");
            var e = Assert.Throws<UpdateException>(() => server.Source().Download(Next, "es", _ => { }, CancellationToken.None));
            Assert.Equal(UpdateFailure.Mismatch, e.Failure);
        }

        [Fact]
        public void While_a_key_is_replaced_both_are_good_and_a_broken_key_is_none()
        {
            var signed = Encoding.ASCII.GetBytes("lista");
            string By(ECDsa key) => Convert.ToBase64String(key.SignData(signed, HashAlgorithmName.SHA256));
            var both = new[] { "", "AAAA", Convert.ToBase64String(new byte[64]), PublicOf(Theirs), PublicOf(Ours) };
            Assert.True(ReleaseSignature.IsValid(signed, By(Ours), both));
            Assert.True(ReleaseSignature.IsValid(signed, By(Theirs), both));
            Assert.False(ReleaseSignature.IsValid(signed, By(Theirs), new[] { PublicOf(Ours) }));
            Assert.False(ReleaseSignature.IsValid(signed, By(Ours), new string[0]));
        }

        [Fact]
        public void FABX_ships_with_a_key_that_can_be_used()
        {
            Assert.NotEmpty(ReleaseSignature.Keys);
            foreach (var key in ReleaseSignature.Keys)
            {
                var point = Convert.FromBase64String(key);
                Assert.Equal(64, point.Length);
                using var _ = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = point.Take(32).ToArray(), Y = point.Skip(32).ToArray() } });   // a point of the curve
            }
        }

        [Theory]
        [InlineData("missing")]
        [InlineData("cut short")]
        [InlineData("round and round")]
        [InlineData("somewhere else")]
        public void A_download_that_fails_says_so_and_leaves_nothing(string how)
        {
            var before = Downloads();
            using var server = Published();
            using var elsewhere = new Server();
            elsewhere.Answer("/msi", Package);
            switch (how)
            {
                case "missing": server.Remove("/store/msi"); break;
                case "cut short": server.Answer("/store/msi", Package, saidLength: Package.Length + 10); break;
                case "round and round": server.Redirect("/store/msi", "/store/msi"); break;
                case "somewhere else": server.Redirect("/store/msi", elsewhere.Address + "msi"); break;
            }
            var e = Assert.Throws<UpdateException>(() => server.Source().Download(Next, "es", _ => { }, CancellationToken.None));
            Assert.Equal(UpdateFailure.Download, e.Failure);
            Assert.Empty(elsewhere.Requests);
            Assert.Equal(before, Downloads());
        }

        [Theory] // GitHub does it now and then
        [InlineData(1, true)]
        [InlineData(2, true)]
        [InlineData(100, false)]
        public void A_connection_that_is_dropped_is_tried_again_and_not_for_ever(int times, bool works)
        {
            using var server = Published();
            server.Drop("/store/sig", times);
            if (works) server.Source().Download(Next, "es", _ => { }, CancellationToken.None).Dispose();
            else Assert.Equal(UpdateFailure.Download, Assert.Throws<UpdateException>(() => server.Source().Download(Next, "es", _ => { }, CancellationToken.None)).Failure);
            Assert.InRange(server.Requests.Count(request => request.Contains(" /store/sig ")), Math.Min(times + 1, 3), 6);   // .NET asks each time once more by itself
        }

        [Fact]
        public void Leaving_stops_the_download()
        {
            var before = Downloads();
            using var server = Published();
            using var leaving = new CancellationTokenSource();
            Assert.ThrowsAny<OperationCanceledException>(() => server.Source().Download(Next, "es", _ => leaving.Cancel(), leaving.Token));
            Assert.Equal(before, Downloads());
        }

        /// <summary>Only in GitHub Actions: on a person's PC the tests connect to nothing.</summary>
        private sealed class OnGitHubFactAttribute : FactAttribute
        {
            public OnGitHubFactAttribute() { if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true") Skip = "only in GitHub Actions"; }
        }

        [OnGitHubFact]   // the names and addresses of a real release, as this updater expects them
        public void The_version_published_on_GitHub_can_be_found_and_downloaded()
        {
            var source = new UpdateSource();
            var latest = source.Latest();
            Assert.NotNull(latest);
            foreach (var language in new[] { "es", "en" })
                using (var package = source.Download(latest!, language, _ => { }, CancellationToken.None))
                    Assert.InRange(new FileInfo(package.Path).Length, 1_000_000, UpdateSource.MaxPackageBytes);
        }

        [Theory]
        [InlineData("https://github.com/Oscar1016/FABX-antivirus/releases/latest", true)]
        [InlineData("https://release-assets.githubusercontent.com/x?sig=1", true)]
        [InlineData("https://objects.githubusercontent.com/x", true)]
        [InlineData("http://github.com/x", false)]
        [InlineData("https://github.com.evil.example/x", false)]
        [InlineData("https://evilgithubusercontent.com/x", false)]
        [InlineData("https://github.com:8443/x", false)]
        [InlineData("https://github.com@evil.example/x", false)]
        [InlineData("https://user@github.com/x", false)]
        [InlineData("https://gist.github.com/x", false)]
        public void Only_GitHub_over_https(string address, bool allowed) => Assert.Equal(allowed, UpdateSource.IsGitHub(new Uri(address)));

        /// <summary>A tiny HTTP server on this PC.</summary>
        private sealed class Server : IDisposable
        {
            private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
            private readonly ConcurrentDictionary<string, (string Head, byte[] Body)> _answers = new();
            private readonly ConcurrentQueue<string> _requests = new();
            private readonly ConcurrentDictionary<string, int> _drops = new();
            private readonly int _port;

            public Server()
            {
                _listener.Start();
                _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                new Thread(Serve) { IsBackground = true }.Start();
            }

            public string Address => $"http://127.0.0.1:{_port}/";
            public string[] Requests => _requests.ToArray();
            public UpdateSource Source() => new(new Uri(Address + "repo/"), a => a.Host == "127.0.0.1" && a.Port == _port, new[] { PublicOf(Ours) });

            public void Answer(string path, byte[] body, int? saidLength = null) => _answers[path] = ($"HTTP/1.1 200 OK\r\nContent-Length: {saidLength ?? body.Length}\r\n", body);
            public void Redirect(string path, string location) => _answers[path] = ($"HTTP/1.1 302 Found\r\nLocation: {location}\r\nContent-Length: 0\r\n", Array.Empty<byte>());
            public void Remove(string path) => _answers.TryRemove(path, out _);
            /// <summary>Hangs up without a word the first times it is asked for this.</summary>
            public void Drop(string path, int times) => _drops[path] = times;

            public static IEnumerable<string> HeadersOf(string request) =>
                request.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(l => l.Substring(0, l.IndexOf(':')));

            private void Serve()
            {
                while (true)
                {
                    TcpClient client;
                    try { client = _listener.AcceptTcpClient(); }
                    catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException) { return; }
                    try
                    {
                        using (client)
                        using (var stream = client.GetStream())
                        {
                            var request = new StringBuilder();
                            int b;
                            while (!request.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal) && (b = stream.ReadByte()) >= 0) request.Append((char)b);
                            var text = request.ToString();
                            _requests.Enqueue(text);
                            var line = text.Split(' ');
                            if (_drops.TryGetValue(line[1], out var left) && left > 0) { _drops[line[1]] = left - 1; continue; }
                            var (head, body) = _answers.TryGetValue(line[1], out var known) ? known : ("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\n", Array.Empty<byte>());
                            var bytes = Encoding.ASCII.GetBytes(head + "Connection: close\r\n\r\n");
                            stream.Write(bytes, 0, bytes.Length);
                            if (line[0] != "HEAD") stream.Write(body, 0, body.Length);
                        }
                    }
                    catch (IOException) { }   // the client left
                }
            }

            public void Dispose() => _listener.Stop();
        }
    }
}
