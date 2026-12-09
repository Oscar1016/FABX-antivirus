using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Fabx.Core.Engine;
using Fabx.Core.Ipc;
using Fabx.Core.Native;
using Xunit;

namespace Fabx.Core.Tests
{
    public class PipeTests
    {
        private static string NewName() => "FABX-Test-" + Guid.NewGuid().ToString("N");

        private static string ThisExe() => Process.GetCurrentProcess().MainModule!.FileName;

        private static FabxPipeServer StartServer(string name, Func<PipeRequest, PeerInfo, PeerLevel, PipeResponse> handle,
            Func<PeerInfo, PeerLevel> level, List<string>? reports = null, TimeSpan? retry = null)
            => new FabxPipeServer(name, handle, level, m => { if (reports != null) lock (reports) reports.Add(m); }, retry, SddlForTests);

        /// <summary>The real SDDL plus full control for the test user, who is not SYSTEM and so could not open a second instance.</summary>
        private static readonly string SddlForTests = PipeNames.Sddl + "(A;;GA;;;" + WindowsIdentity.GetCurrent().User!.Value + ")";

        private static PipeResponse Ok() => new PipeResponse { Ok = true };

        [Fact]
        public void A_request_round_trips_and_status_waits_for_a_change()
        {
            var name = NewName();
            var release = new ManualResetEventSlim(false);
            PeerInfo? seen = null;
            var server = StartServer(name, (req, peer, level) =>
            {
                seen = peer;
                if (req.Op == Ops.Status)
                {
                    if (req.AfterVersion >= 0) release.Wait(TimeSpan.FromSeconds(20));
                    return new PipeResponse { Ok = true, Status = new EngineStatus { Version = req.AfterVersion + 1, Learning = true } };
                }
                return new PipeResponse
                {
                    Ok = true,
                    History = new List<HistoryEntry> { new HistoryEntry { Verdict = "x", Reason = "r", TimeUtc = DateTime.UtcNow } },
                };
            }, _ => PeerLevel.Tray);
            try
            {
                var client = new FabxPipeClient(name, ThisExe());

                var history = client.Send(new PipeRequest { Op = Ops.History, Count = 5 }, TimeSpan.FromSeconds(10));
                Assert.True(history.Ok);
                Assert.Single(history.History!);
                Assert.Equal("x", history.History![0].Verdict);

                // The peer is the test process itself, read from the connection.
                Assert.NotNull(seen);
                Assert.Equal(Process.GetCurrentProcess().Id, seen!.Pid);
                Assert.Equal(ThisExe(), seen.ImagePath, ignoreCase: true);
                Assert.Equal(Process.GetCurrentProcess().SessionId, seen.SessionId);
                Assert.Equal(Elevation.IsElevated(), seen.Elevated);

                // A long poll waits for the change, and another request is served meanwhile.
                PipeResponse? polled = null;
                Exception? pollError = null;
                var poll = new Thread(() => { try { polled = client.Send(new PipeRequest { Op = Ops.Status, AfterVersion = 7 }, TimeSpan.FromSeconds(30)); } catch (Exception e) { pollError = e; } });
                poll.Start();
                Thread.Sleep(500);
                Assert.Null(polled);
                var quick = client.Send(new PipeRequest { Op = Ops.History, Count = 1 }, TimeSpan.FromSeconds(10));
                Assert.True(quick.Ok);
                release.Set();
                Assert.True(poll.Join(TimeSpan.FromSeconds(10)));
                Assert.True(pollError == null, pollError?.ToString());
                Assert.NotNull(polled);
                Assert.True(polled!.Ok, polled.Error);
                Assert.NotNull(polled.Status);
                Assert.Equal(8, polled.Status!.Version);
                Assert.True(polled.Status.Learning);
            }
            finally { release.Set(); server.Dispose(); }
        }

        [Fact]
        public void Refused_client_gets_no_answer_but_the_error()
        {
            var name = NewName();
            var called = false;
            var server = StartServer(name, (_, _, _) => { called = true; return Ok(); }, _ => PeerLevel.Refused);
            try
            {
                var r = new FabxPipeClient(name, ThisExe()).Send(new PipeRequest { Op = Ops.Status, AfterVersion = -1 }, TimeSpan.FromSeconds(10));
                Assert.False(r.Ok);
                Assert.Equal("cliente no reconocido", r.Error);
                Assert.Null(r.Status);
                Assert.False(called);
            }
            finally { server.Dispose(); }
        }

        [Fact]
        public void Tray_level_cannot_release_or_allow_network()
        {
            var name = NewName();
            var calls = new List<string>();
            var server = StartServer(name, (req, _, _) => { lock (calls) calls.Add(req.Op); return Ok(); }, _ => PeerLevel.Tray);
            try
            {
                var client = new FabxPipeClient(name, ThisExe());
                foreach (var op in new[] { Ops.ReleaseGroup, Ops.AllowNetwork })
                {
                    var r = client.Send(new PipeRequest { Op = op, Id = "g1" }, TimeSpan.FromSeconds(10));
                    Assert.False(r.Ok);
                    Assert.Equal("necesita confirmación de Windows", r.Error);
                }
                Assert.Empty(calls);
                Assert.True(client.Send(new PipeRequest { Op = Ops.CloseGroup, Id = "g1" }, TimeSpan.FromSeconds(10)).Ok);
                Assert.Equal(new[] { Ops.CloseGroup }, calls);
            }
            finally { server.Dispose(); }
        }

        [Theory]
        [InlineData(PeerLevel.Refused, new string[0])]
        [InlineData(PeerLevel.Tray, new[] { "status", "history", "close-group", "keep-blocked", "close-program", "enable-freezing", "remove-approval" })]
        [InlineData(PeerLevel.Elevated, new[] { "status", "history", "close-group", "keep-blocked", "close-program", "enable-freezing", "remove-approval", "release-group", "allow-network" })]
        public void Authorization_matrix(PeerLevel level, string[] allowed)
        {
            var all = new[] { "status", "history", "close-group", "keep-blocked", "close-program", "enable-freezing", "remove-approval", "release-group", "allow-network" };
            foreach (var op in all)
                Assert.Equal(Array.IndexOf(allowed, op) >= 0, Authorization.Allows(level, op));
            Assert.False(Authorization.Allows(level, "made-up"));
            Assert.False(Authorization.Allows(level, ""));
        }

        [Theory]
        [InlineData(@"C:\Program Files\FABX\FABX.Approve.exe", true, PeerLevel.Elevated)]
        [InlineData(@"c:\program files\fabx\fabx.approve.exe", true, PeerLevel.Elevated)]
        [InlineData(@"C:\Program Files\FABX\FABX.Approve.exe", false, PeerLevel.Tray)]
        [InlineData(@"C:\Program Files\FABX\FABX.Tray.exe", false, PeerLevel.Tray)]
        [InlineData(@"C:\Program Files\FABX\FABX.Tray.exe", true, PeerLevel.Tray)]
        [InlineData(@"C:\Program Files\FABX\FABX.Approve2.exe", true, PeerLevel.Refused)]
        [InlineData(@"C:\Program Files\FABX\FABX.Approve.exe.exe", true, PeerLevel.Refused)]
        [InlineData(@"C:\Program Files\FABX\sub\FABX.Approve.exe", true, PeerLevel.Refused)]
        [InlineData(@"C:\Program Files\FABX2\FABX.Approve.exe", true, PeerLevel.Refused)]
        [InlineData(@"C:\Users\x\AppData\Local\Temp\FABX.Approve.exe", true, PeerLevel.Refused)]
        [InlineData(@"C:\Program Files\FABX\FABX.Service.exe", true, PeerLevel.Refused)]
        [InlineData(@"", true, PeerLevel.Refused)]
        public void LevelOf_needs_the_exact_image_and_elevation(string image, bool elevated, PeerLevel expected)
        {
            var peer = new PeerInfo(1234, image, 1, elevated);
            Assert.Equal(expected, Authorization.LevelOf(peer, @"C:\Program Files\FABX"));
            Assert.Equal(expected, Authorization.LevelOf(peer, @"C:\Program Files\FABX\"));
        }

        [Fact]
        public void A_second_program_cannot_create_an_instance_of_the_pipe()
        {
            // Administrators get full access through the pipe's SDDL, so this only holds for a non-elevated process.
            if (Elevation.IsElevated()) return; // skipped: the test process is elevated (run it non-elevated to exercise it)

            var name = NewName();
            // The server with the real SDDL, as the service has it.
            var server = new FabxPipeServer(name, (_, _, _) => Ok(), _ => PeerLevel.Tray, _ => { });
            try
            {
                Assert.True(WaitFor(() => File.Exists(@"\\.\pipe\" + name), 5000));   // the listening instance exists

                var sa = new NativeMethods.SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<NativeMethods.SECURITY_ATTRIBUTES>() };
                var handle = NativeMethods.CreateNamedPipe(@"\\.\pipe\" + name, NativeMethods.PIPE_ACCESS_DUPLEX,
                    NativeMethods.PIPE_TYPE_BYTE | NativeMethods.PIPE_READMODE_BYTE | NativeMethods.PIPE_WAIT, 16, 4096, 4096, 0, ref sa);
                var error = Marshal.GetLastWin32Error();
                if (handle != NativeMethods.InvalidHandleValue) NativeMethods.CloseHandle(handle);
                Assert.Equal(NativeMethods.InvalidHandleValue, handle);
                Assert.Equal(NativeMethods.ERROR_ACCESS_DENIED, error);
            }
            finally { server.Dispose(); }
        }

        [Fact]
        public void Client_refuses_a_server_with_another_image()
        {
            var name = NewName();
            var called = false;
            var server = StartServer(name, (_, _, _) => { called = true; return Ok(); }, _ => PeerLevel.Tray);
            try
            {
                var client = new FabxPipeClient(name, @"C:\Windows\System32\notepad.exe");
                Assert.Throws<UntrustedServerException>(() =>
                    client.Send(new PipeRequest { Op = Ops.History, Count = 1 }, TimeSpan.FromSeconds(10)));
                Assert.False(called);
            }
            finally { server.Dispose(); }
        }

        [Fact]
        public void Without_a_server_the_client_fails_with_a_timeout_or_io_error()
        {
            var client = new FabxPipeClient(NewName(), ThisExe());
            var ex = Record.Exception(() => client.Send(new PipeRequest { Op = Ops.History, Count = 1 }, TimeSpan.FromSeconds(1)));
            Assert.True(ex is TimeoutException || ex is IOException, ex?.ToString());
        }

        [Fact]
        public void Messages_over_one_MiB_are_refused()
        {
            var name = NewName();
            var called = false;
            var server = StartServer(name, (_, _, _) => { called = true; return Ok(); }, _ => PeerLevel.Tray);
            try
            {
                using (var raw = OpenRaw(name))
                {
                    var header = BitConverter.GetBytes(PipeFraming.MaxMessageBytes + 1);
                    raw.Write(header, 0, 4);
                    raw.Flush();
                    var answer = ReadAnswer(raw);
                    Assert.False(answer.Ok);
                    Assert.Equal("mensaje no válido", answer.Error);
                    Assert.Equal(0, raw.Read(new byte[1], 0, 1));   // closed
                }
                Assert.Throws<InvalidDataException>(() => PipeFraming.Write(new MemoryStream(), new byte[PipeFraming.MaxMessageBytes + 1]));
                Assert.False(called);

                // One bad client does not stop the server.
                Assert.True(new FabxPipeClient(name, ThisExe()).Send(new PipeRequest { Op = Ops.History, Count = 1 }, TimeSpan.FromSeconds(10)).Ok);
            }
            finally { server.Dispose(); }
        }

        [Fact]
        public void A_malformed_message_is_answered_and_the_server_keeps_serving()
        {
            var name = NewName();
            var called = false;
            var server = StartServer(name, (_, _, _) => { called = true; return Ok(); }, _ => PeerLevel.Tray);
            try
            {
                foreach (var junk in new[] { "not json", "{\"op\":\"\"}", "{\"op\":\"status\",\"afterVersion\":-1,\"count\":\"x\"}", "{\"op\":\"history\",\"count\":0}", "{\"op\":\"close-group\"}" })
                {
                    using var raw = OpenRaw(name);
                    PipeFraming.Write(raw, Encoding.UTF8.GetBytes(junk));
                    var answer = ReadAnswer(raw);
                    Assert.False(answer.Ok);
                    Assert.Equal("mensaje no válido", answer.Error);
                }
                // A client that connects and leaves.
                OpenRaw(name).Dispose();
                Assert.False(called);
                Assert.True(new FabxPipeClient(name, ThisExe()).Send(new PipeRequest { Op = Ops.History, Count = 1 }, TimeSpan.FromSeconds(10)).Ok);
            }
            finally { server.Dispose(); }
        }

        [Fact]
        public void A_handler_that_throws_gives_an_error_and_the_server_keeps_serving()
        {
            var name = NewName();
            var n = 0;
            var server = StartServer(name, (_, _, _) => { if (Interlocked.Increment(ref n) == 1) throw new InvalidOperationException("boom"); return Ok(); }, _ => PeerLevel.Tray);
            try
            {
                var client = new FabxPipeClient(name, ThisExe());
                var first = client.Send(new PipeRequest { Op = Ops.History, Count = 1 }, TimeSpan.FromSeconds(10));
                Assert.False(first.Ok);
                Assert.True(client.Send(new PipeRequest { Op = Ops.History, Count = 1 }, TimeSpan.FromSeconds(10)).Ok);
            }
            finally { server.Dispose(); }
        }

        [Fact]
        public void When_another_program_holds_the_name_the_server_reports_it_and_retries()
        {
            var name = NewName();
            var reports = new List<string>();
            var sa = new NativeMethods.SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<NativeMethods.SECURITY_ATTRIBUTES>() };
            var squatter = NativeMethods.CreateNamedPipe(@"\\.\pipe\" + name, NativeMethods.PIPE_ACCESS_DUPLEX | NativeMethods.FILE_FLAG_FIRST_PIPE_INSTANCE,
                NativeMethods.PIPE_TYPE_BYTE | NativeMethods.PIPE_WAIT, 1, 4096, 4096, 0, ref sa);
            Assert.NotEqual(NativeMethods.InvalidHandleValue, squatter);
            FabxPipeServer? server = null;
            try
            {
                server = StartServer(name, (_, _, _) => Ok(), _ => PeerLevel.Tray, reports, TimeSpan.FromMilliseconds(200));
                Assert.True(WaitFor(() => { lock (reports) return reports.Count > 0; }, 5000));
                lock (reports) Assert.StartsWith("otro programa ocupa el canal de FABX", reports[0]);

                NativeMethods.CloseHandle(squatter);
                squatter = NativeMethods.InvalidHandleValue;

                var client = new FabxPipeClient(name, ThisExe());
                var deadline = DateTime.UtcNow.AddSeconds(10);
                PipeResponse? r = null;
                while (DateTime.UtcNow < deadline && r == null)
                {
                    try { r = client.Send(new PipeRequest { Op = Ops.History, Count = 1 }, TimeSpan.FromSeconds(1)); }
                    catch (Exception e) when (e is TimeoutException || e is IOException) { Thread.Sleep(100); }
                }
                Assert.NotNull(r);
                Assert.True(r!.Ok);
            }
            finally
            {
                if (squatter != NativeMethods.InvalidHandleValue) NativeMethods.CloseHandle(squatter);
                server?.Dispose();
            }
        }

        private static bool WaitFor(Func<bool> condition, int ms)
        {
            var end = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < end) { if (condition()) return true; Thread.Sleep(50); }
            return condition();
        }

        private static NamedPipeClientStream OpenRaw(string name)
        {
            var raw = new NamedPipeClientStream(".", name, PipeAccessRights.ReadData | PipeAccessRights.WriteData,
                PipeOptions.None, TokenImpersonationLevel.Identification, HandleInheritability.None);
            raw.Connect(5000);
            return raw;
        }

        private static PipeResponse ReadAnswer(Stream s)
        {
            var bytes = PipeFraming.Read(s, TimeSpan.FromSeconds(10));
            return Messages.ParseResponse(bytes)!;
        }
    }
}
