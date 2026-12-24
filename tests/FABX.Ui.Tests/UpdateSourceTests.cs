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

        /// <summary>A published 0.7.0 whose files come, as in GitHub, through a redirection.</summary>
        private static Server Published(byte[]? package = null, string? sums = null)
        {
            var server = new Server();
            server.Redirect("/repo/releases/latest", "/repo/releases/tag/v0.7.0");
            server.Redirect(Files + "SHA256SUMS.txt", "/store/sums");
            server.Redirect(Files + Name, "/store/msi");
            server.Answer("/store/sums", Encoding.ASCII.GetBytes(sums ?? $"{Sha(Package)}  {Name}\n{new string('a', 64)}  FABX-0.7.0-x64-en.msi\n"));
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
            private readonly int _port;

            public Server()
            {
                _listener.Start();
                _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                new Thread(Serve) { IsBackground = true }.Start();
            }

            public string Address => $"http://127.0.0.1:{_port}/";
            public string[] Requests => _requests.ToArray();
            public UpdateSource Source() => new(new Uri(Address + "repo/"), a => a.Host == "127.0.0.1" && a.Port == _port);

            public void Answer(string path, byte[] body, int? saidLength = null) => _answers[path] = ($"HTTP/1.1 200 OK\r\nContent-Length: {saidLength ?? body.Length}\r\n", body);
            public void Redirect(string path, string location) => _answers[path] = ($"HTTP/1.1 302 Found\r\nLocation: {location}\r\nContent-Length: 0\r\n", Array.Empty<byte>());
            public void Remove(string path) => _answers.TryRemove(path, out _);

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
