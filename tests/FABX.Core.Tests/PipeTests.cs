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
        private static readonly string SddlForTests = PipeNames.Dacl + "(A;;GA;;;" + WindowsIdentity.GetCurrent().User!.Value + ")";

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
                var client = TestClient(name);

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
        public void An_elevated_request_is_refused_when_the_module_check_says_so_and_tray_requests_still_pass()
        {
            var name = NewName();
            var called = 0;
            var checks = 0;
            var server = new FabxPipeServer(name, (_, _, _) => { called++; return Ok(); }, _ => PeerLevel.Elevated, _ => { }, TimeSpan.FromSeconds(1), SddlForTests,
                null, (_, _) => { checks++; return ModuleCheck.Refusal; });
            try
            {
                var client = TestClient(name);
                Assert.True(client.Send(new PipeRequest { Op = Ops.History, Count = 1 }, TimeSpan.FromSeconds(10)).Ok);   // a Tray-level op is not checked
                Assert.Equal(0, checks);
                var r = client.Send(new PipeRequest { Op = Ops.AllowNetwork, Id = "x" }, TimeSpan.FromSeconds(10));
                Assert.False(r.Ok);
                Assert.Equal("el ayudante tiene cargado código de fuera de Windows y de FABX", r.Error);
                Assert.Equal(1, checks);
                Assert.Equal(1, called);
            }
            finally { server.Dispose(); }
        }

        [Fact]
        public void Refused_client_gets_no_answer_but_the_error()
        {
            var name = NewName();
            var called = false;
            var server = StartServer(name, (_, _, _) => { called = true; return Ok(); }, _ => PeerLevel.Refused);
            try
            {
                // The server answers a refused client before reading anything, and closes. So that the test takes the same path every
                // time, the client writes only once the answer is there and the server's end is surely closed (Dispose closes every
                // instance): its write fails, and it still has to read the error.
                var client = TestClient(name);
                client.BeforeWrite = pipe =>
                {
                    Assert.True(WaitFor(() => BytesWaiting(pipe) > 0, 5000));
                    server.Dispose();
                };
                var r = client.Send(new PipeRequest { Op = Ops.Status, AfterVersion = -1 }, TimeSpan.FromSeconds(10));
                Assert.False(r.Ok);
                Assert.Equal("cliente no reconocido", r.Error);
                Assert.Null(r.Status);
                Assert.False(called);
            }
            finally { server.Dispose(); }
        }

        [Fact]
        public void A_client_that_is_slow_to_write_still_gets_the_refusal_sent_before_the_server_closed()
        {
            var name = NewName();
            var server = StartServer(name, (_, _, _) => Ok(), _ => PeerLevel.Refused);
            try
            {
                var client = TestClient(name);
                client.BeforeWrite = _ => Thread.Sleep(20);   // a cold start or a busy machine between connecting and writing
                for (var i = 0; i < 20; i++)
                {
                    var r = client.Send(new PipeRequest { Op = Ops.History, Count = 1 }, TimeSpan.FromSeconds(10));
                    Assert.False(r.Ok);
                    Assert.Equal("cliente no reconocido", r.Error);
                }
            }
            finally { server.Dispose(); }
        }

        [Fact]
        public void When_the_server_closes_without_answering_the_client_fails_with_the_error_of_its_write()
        {
            var name = NewName();
            var server = StartServer(name, (_, _, _) => Ok(), _ => PeerLevel.Tray);
            try
            {
                var client = TestClient(name);
                client.BeforeWrite = _ => server.Dispose();   // every instance closed, nothing written to this client
                var ex = Record.Exception(() => client.Send(new PipeRequest { Op = Ops.History, Count = 1 }, TimeSpan.FromSeconds(10)));
                Assert.NotNull(ex);
                Assert.Equal(typeof(IOException), ex!.GetType());   // the write's error, not the end of stream the read then meets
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
                var client = TestClient(name);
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

        [Theory]
        [InlineData(@"C:\PF\FABX\FABX.Approve.exe", true)]
        [InlineData(@"C:\PF\FABX\FABX.Tray.exe", true)]
        [InlineData(@"C:\PF\FABX\FABX.Service.exe", true)]
        [InlineData(@"c:\pf\fabx\fabx.approve.EXE", true)]
        [InlineData(@"C:\PF\FABX\FABX.FakeStealer.exe", false)]
        [InlineData(@"C:\PF\FABX\FABX.Other.exe", false)]
        [InlineData(@"C:\PF\FABX\FABX.Approve.exe.exe", false)]
        [InlineData(@"C:\PF\FABX\sub\FABX.Approve.exe", false)]
        [InlineData(@"C:\PF\FABX-evil\FABX.Approve.exe", false)]
        [InlineData(@"C:\Users\x\Temp\FABX.Approve.exe", false)]
        [InlineData(@"", false)]
        [InlineData(null, false)]
        public void IsOwnProgram_is_only_the_three_programs_directly_in_the_folder(string? image, bool expected)
        {
            Assert.Equal(expected, Authorization.IsOwnProgram(image, @"C:\PF\FABX"));
            Assert.Equal(expected, Authorization.IsOwnProgram(image, @"C:\PF\FABX\"));
        }

        [Fact]
        public void IsOwnProgram_is_false_without_a_folder()
        {
            Assert.False(Authorization.IsOwnProgram(@"C:\PF\FABX\FABX.Approve.exe", null));
            Assert.False(Authorization.IsOwnProgram(@"C:\PF\FABX\FABX.Approve.exe", ""));
        }

        [Fact]
        public void A_second_program_cannot_create_an_instance_of_the_pipe()
        {
            // Administrators get full access through the pipe's SDDL, so this only holds for a non-elevated process.
            if (Elevation.IsElevated()) return; // skipped: the test process is elevated (run it non-elevated to exercise it)

            var name = NewName();
            // The server with the real SDDL, as the service has it.
            var server = new FabxPipeServer(name, (_, _, _) => Ok(), _ => PeerLevel.Tray, _ => { }, null, PipeNames.Dacl);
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
            var client = TestClient(NewName());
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
                Assert.True(TestClient(name).Send(new PipeRequest { Op = Ops.History, Count = 1 }, TimeSpan.FromSeconds(10)).Ok);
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
                Assert.True(TestClient(name).Send(new PipeRequest { Op = Ops.History, Count = 1 }, TimeSpan.FromSeconds(10)).Ok);
            }
            finally { server.Dispose(); }
        }

        [Fact]
        public void No_answer_after_the_request_was_written_is_an_AnswerLostException()
        {
            var name = NewName();
            var server = StartServer(name, (_, _, _) => { Thread.Sleep(3000); return Ok(); }, _ => PeerLevel.Tray);
            try
            {
                var client = TestClient(name);
                var ex = Record.Exception(() => client.Send(new PipeRequest { Op = Ops.History, Count = 1 }, TimeSpan.FromSeconds(1)));
                Assert.IsType<AnswerLostException>(ex);   // the server had the whole request: it may have acted on it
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
                var client = TestClient(name);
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

                var client = TestClient(name);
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

        private static FabxPipeClient TestClient(string name) => new FabxPipeClient(name, ThisExe(), WindowsIdentity.GetCurrent().User!.Value);

        [Fact]
        public void Client_refuses_a_pipe_owned_by_an_ordinary_user()
        {
            if (Elevation.IsElevated()) return;   // an elevated test process owns its pipes as Administrators: run it non-elevated to exercise this
            var name = NewName();
            var called = false;
            var server = StartServer(name, (_, _, _) => { called = true; return Ok(); }, _ => PeerLevel.Tray);
            try
            {
                var client = new FabxPipeClient(name, ThisExe());   // production client: owner must be SYSTEM or Administrators
                Assert.Throws<UntrustedServerException>(() => client.Send(new PipeRequest { Op = Ops.History, Count = 1 }, TimeSpan.FromSeconds(10)));
                Assert.False(called);
            }
            finally { server.Dispose(); }
        }

        [Fact]
        public void More_than_16_simultaneous_connections_are_all_served_and_a_new_client_still_is()
        {
            var name = NewName();
            var gate = new ManualResetEventSlim(false);
            var inside = 0;
            var maxInside = 0;
            var server = StartServer(name, (_, _, _) =>
            {
                var now = Interlocked.Increment(ref inside);
                lock (gate) maxInside = Math.Max(maxInside, now);
                gate.Wait(TimeSpan.FromSeconds(20));
                Interlocked.Decrement(ref inside);
                return Ok();
            }, _ => PeerLevel.Tray);
            server.MaxConnectionsPerClient = 100;   // every test client is this process
            try
            {
                var results = new PipeResponse?[20];
                var errors = new Exception?[20];
                var threads = new List<Thread>();
                for (var i = 0; i < 20; i++)
                {
                    var n = i;
                    var t = new Thread(() =>
                    {
                        try { results[n] = TestClient(name).Send(new PipeRequest { Op = Ops.History, Count = 1 }, TimeSpan.FromSeconds(40)); }
                        catch (Exception e) { errors[n] = e; }
                    });
                    threads.Add(t);
                    t.Start();
                }
                Assert.True(WaitFor(() => Volatile.Read(ref inside) >= 15, 10000));
                Thread.Sleep(300);
                gate.Set();
                foreach (var t in threads) Assert.True(t.Join(TimeSpan.FromSeconds(40)));
                for (var i = 0; i < 20; i++) { Assert.Null(errors[i]); Assert.True(results[i]!.Ok); }
                Assert.True(maxInside <= FabxPipeServer.MaxInstances - 1, "at most 15 served at once, was " + maxInside);

                Assert.True(TestClient(name).Send(new PipeRequest { Op = Ops.History, Count = 1 }, TimeSpan.FromSeconds(10)).Ok);
            }
            finally { gate.Set(); server.Dispose(); }
        }

        [Fact]
        public void A_connect_and_close_storm_does_not_stop_the_server_or_lose_the_name()
        {
            var name = NewName();
            var reports = new List<string>();
            var server = StartServer(name, (_, _, _) => Ok(), _ => PeerLevel.Tray, reports);
            var stop = false;
            var missing = 0;
            try
            {
                Assert.True(WaitFor(() => File.Exists(@"\\.\pipe\" + name), 5000));
                var watcher = new Thread(() => { while (!Volatile.Read(ref stop)) { if (!File.Exists(@"\\.\pipe\" + name)) Interlocked.Increment(ref missing); Thread.Sleep(1); } });
                watcher.Start();
                var workers = new List<Thread>();
                for (var w = 0; w < 4; w++)
                {
                    var t = new Thread(() =>
                    {
                        for (var i = 0; i < 60; i++)
                        {
                            try { OpenRaw(name).Dispose(); } catch (Exception e) when (e is TimeoutException || e is IOException) { }
                        }
                    });
                    workers.Add(t);
                    t.Start();
                }
                foreach (var t in workers) Assert.True(t.Join(TimeSpan.FromSeconds(60)));
                Volatile.Write(ref stop, true);
                watcher.Join();
                Assert.Equal(0, missing);
                Assert.True(TestClient(name).Send(new PipeRequest { Op = Ops.History, Count = 1 }, TimeSpan.FromSeconds(10)).Ok);
                lock (reports) Assert.Empty(reports);
            }
            finally { Volatile.Write(ref stop, true); server.Dispose(); }
        }

        [Fact]
        public void A_client_that_sends_nothing_is_dropped_after_about_5_seconds_and_others_are_served_meanwhile()
        {
            var name = NewName();
            var server = StartServer(name, (_, _, _) => Ok(), _ => PeerLevel.Tray);
            try
            {
                using var idle = OpenRaw(name);
                var clock = Stopwatch.StartNew();
                Assert.True(TestClient(name).Send(new PipeRequest { Op = Ops.History, Count = 1 }, TimeSpan.FromSeconds(10)).Ok);
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3));
                int read;
                try { read = idle.Read(new byte[1], 0, 1); } catch (IOException) { read = 0; }
                Assert.Equal(0, read);                  // the server closed the connection
                Assert.InRange(clock.Elapsed.TotalSeconds, 4.0, 9.0);
            }
            finally { server.Dispose(); }
        }

        [Fact]
        public void A_refused_client_is_answered_at_once_without_sending_anything()
        {
            var name = NewName();
            var server = StartServer(name, (_, _, _) => Ok(), _ => PeerLevel.Refused);
            try
            {
                using var raw = OpenRaw(name);
                var clock = Stopwatch.StartNew();
                var answer = ReadAnswer(raw);
                Assert.Equal("cliente no reconocido", answer.Error);
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3));
            }
            finally { server.Dispose(); }
        }

        [Fact]
        public void A_client_gets_at_most_two_long_polls_at_a_time_and_the_third_is_answered_at_once()
        {
            var name = NewName();
            var gate = new ManualResetEventSlim(false);
            var waiting = 0;
            var versions = new List<long>();
            var pollErrors = new List<Exception>();
            var server = StartServer(name, (req, _, _) =>
            {
                lock (versions) versions.Add(req.AfterVersion);
                if (req.AfterVersion >= 0) { Interlocked.Increment(ref waiting); gate.Wait(TimeSpan.FromSeconds(20)); }
                return new PipeResponse { Ok = true, Status = new EngineStatus { Version = 1 } };
            }, _ => PeerLevel.Tray);
            try
            {
                var threads = new List<Thread>();
                for (var i = 0; i < 2; i++)
                {
                    var t = new Thread(() => { try { TestClient(name).Send(new PipeRequest { Op = Ops.Status, AfterVersion = 5 }, TimeSpan.FromSeconds(30)); } catch (Exception e) { lock (pollErrors) pollErrors.Add(e); } });
                    threads.Add(t);
                    t.Start();
                }
                Assert.True(WaitFor(() => Volatile.Read(ref waiting) == 2, 10000));
                var clock = Stopwatch.StartNew();
                var third = TestClient(name).Send(new PipeRequest { Op = Ops.Status, AfterVersion = 5 }, TimeSpan.FromSeconds(30));
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
                Assert.True(third.Ok);
                lock (versions) Assert.Equal(-1, versions[versions.Count - 1]);
                gate.Set();
                foreach (var t in threads) Assert.True(t.Join(TimeSpan.FromSeconds(30)));
                lock (pollErrors) Assert.Empty(pollErrors);

                // Once those polls have ended the client's count is back to zero: two new polls are both long polls again.
                gate.Reset();
                lock (versions) versions.Clear();
                threads.Clear();
                for (var i = 0; i < 2; i++)
                {
                    var t = new Thread(() => { try { TestClient(name).Send(new PipeRequest { Op = Ops.Status, AfterVersion = 5 }, TimeSpan.FromSeconds(30)); } catch (Exception e) { lock (pollErrors) pollErrors.Add(e); } });
                    threads.Add(t);
                    t.Start();
                }
                Assert.True(WaitFor(() => Volatile.Read(ref waiting) == 4, 10000));
                lock (versions) Assert.Equal(new long[] { 5, 5 }, versions);
                gate.Set();
                foreach (var t in threads) Assert.True(t.Join(TimeSpan.FromSeconds(30)));
                lock (pollErrors) Assert.Empty(pollErrors);
            }
            finally { gate.Set(); server.Dispose(); }
        }

        [Fact]
        public void Saturating_the_pipe_and_closing_everything_at_once_never_frees_the_name()
        {
            var name = NewName();
            var gate = new ManualResetEventSlim(false);
            var inside = 0;
            var server = StartServer(name, (_, _, _) => { Interlocked.Increment(ref inside); gate.Wait(TimeSpan.FromSeconds(20)); return Ok(); }, _ => PeerLevel.Tray);
            server.MaxConnectionsPerClient = 100;   // every test client is this process
            var stop = false;
            var stolen = 0;
            try
            {
                var errors = new List<Exception>();
                var threads = new List<Thread>();
                for (var i = 0; i < 20; i++)
                {
                    var t = new Thread(() =>
                    {
                        try { TestClient(name).Send(new PipeRequest { Op = Ops.History, Count = 1 }, TimeSpan.FromSeconds(40)); }
                        catch (Exception e) { lock (errors) errors.Add(e); }
                    });
                    threads.Add(t);
                    t.Start();
                }
                Assert.True(WaitFor(() => Volatile.Read(ref inside) >= 15, 10000));

                // A foreign program tries, over and over, to be the first instance of the name while everything closes.
                var squatter = new Thread(() =>
                {
                    while (!Volatile.Read(ref stop))
                    {
                        var sa = new NativeMethods.SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<NativeMethods.SECURITY_ATTRIBUTES>() };
                        var h = NativeMethods.CreateNamedPipe(@"\\.\pipe\" + name, NativeMethods.PIPE_ACCESS_DUPLEX | NativeMethods.FILE_FLAG_FIRST_PIPE_INSTANCE,
                            NativeMethods.PIPE_TYPE_BYTE | NativeMethods.PIPE_WAIT, 1, 4096, 4096, 0, ref sa);
                        if (h != NativeMethods.InvalidHandleValue) { Interlocked.Increment(ref stolen); NativeMethods.CloseHandle(h); }
                    }
                });
                squatter.Start();
                gate.Set();
                foreach (var t in threads) Assert.True(t.Join(TimeSpan.FromSeconds(40)));
                Assert.True(TestClient(name).Send(new PipeRequest { Op = Ops.History, Count = 1 }, TimeSpan.FromSeconds(10)).Ok);
                Volatile.Write(ref stop, true);
                squatter.Join();
                lock (errors) Assert.Empty(errors);
                Assert.Equal(0, stolen);
            }
            finally { Volatile.Write(ref stop, true); gate.Set(); server.Dispose(); }
        }

        [Fact]
        public void A_client_holds_at_most_four_connections_and_the_next_get_a_short_refusal_at_once()
        {
            var name = NewName();
            var reports = new List<string>();
            var gate = new ManualResetEventSlim(false);
            var handled = 0;
            var big = new List<HistoryEntry>();
            for (var i = 0; i < 500; i++) big.Add(new HistoryEntry { Verdict = "v", Reason = new string('r', 200), TimeUtc = DateTime.UtcNow });
            var server = StartServer(name, (req, _, _) =>
            {
                Interlocked.Increment(ref handled);
                if (req.Count == 1) gate.Wait(TimeSpan.FromSeconds(20));
                return new PipeResponse { Ok = true, History = req.Count == 500 ? big : null };
            }, _ => PeerLevel.Tray, reports);
            var held = new List<NamedPipeClientStream>();
            try
            {
                Assert.Equal(4, server.MaxConnectionsPerClient);
                // Two connections ask for a 500-entry history and never read it; two more wait in the handler.
                for (var i = 0; i < 4; i++)
                {
                    var raw = OpenRaw(name);
                    held.Add(raw);
                    PipeFraming.Write(raw, Messages.Serialize(new PipeRequest { Op = Ops.History, Count = i < 2 ? 500 : 1 }));
                    var expected = i + 1;
                    Assert.True(WaitFor(() => Volatile.Read(ref handled) == expected, 5000));
                }
                Assert.True(WaitFor(() => BytesWaiting(held[0]) > 0 && BytesWaiting(held[1]) > 0, 5000));   // written, and never read

                // Every further connection of this client gets a short refusal at once, before anything is read from it, and is closed.
                for (var i = 0; i < 20; i++)
                {
                    using var raw = OpenRaw(name);
                    var clock = Stopwatch.StartNew();
                    var answer = ReadAnswer(raw);
                    Assert.False(answer.Ok);
                    Assert.Equal("demasiadas conexiones", answer.Error);
                    Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), "answered at once, took " + clock.Elapsed);
                    Assert.Throws<EndOfStreamException>(() => PipeFraming.Read(raw, TimeSpan.FromSeconds(3)));
                }
                // The client the tray uses gets the same answer (the server may close before that client writes).
                var refused = TestClient(name).Send(new PipeRequest { Op = Ops.History, Count = 1 }, TimeSpan.FromSeconds(10));
                Assert.False(refused.Ok);
                Assert.Equal("demasiadas conexiones", refused.Error);
                Assert.Equal(4, Volatile.Read(ref handled));

                // The four held connections still get their own answers, the unread ones too.
                gate.Set();
                for (var i = 0; i < 4; i++)
                {
                    var answer = ReadAnswer(held[i]);
                    Assert.True(answer.Ok);
                    Assert.Equal(i < 2 ? 500 : 0, answer.History?.Count ?? 0);
                }

                // Once the client closes them, it is served again.
                foreach (var h in held) h.Dispose();
                held.Clear();
                Assert.True(TestClient(name).Send(new PipeRequest { Op = Ops.History, Count = 2 }, TimeSpan.FromSeconds(10)).Ok);
                lock (reports) Assert.Empty(reports);
            }
            finally { gate.Set(); foreach (var h in held) h.Dispose(); server.Dispose(); }
        }

        [Fact]
        public void Requests_in_a_row_are_never_refused_as_too_many_while_the_client_holds_three_connections()
        {
            var name = NewName();
            var gate = new ManualResetEventSlim(false);
            var waiting = 0;
            var server = StartServer(name, (req, _, _) =>
            {
                if (req.Count == 7) { Interlocked.Increment(ref waiting); gate.Wait(TimeSpan.FromSeconds(30)); }
                return Ok();
            }, _ => PeerLevel.Tray);
            var errors = new List<Exception>();
            var threads = new List<Thread>();
            try
            {
                for (var i = 0; i < 3; i++)
                {
                    var t = new Thread(() => { try { TestClient(name).Send(new PipeRequest { Op = Ops.History, Count = 7 }, TimeSpan.FromSeconds(40)); } catch (Exception e) { lock (errors) errors.Add(e); } });
                    threads.Add(t);
                    t.Start();
                }
                Assert.True(WaitFor(() => Volatile.Read(ref waiting) == 3, 10000));
                // One connection left: each request has closed its connection before the next one opens, so none is counted twice.
                var client = TestClient(name);
                for (var i = 0; i < 100; i++)
                {
                    var r = client.Send(new PipeRequest { Op = Ops.History, Count = 1 }, TimeSpan.FromSeconds(10));
                    Assert.True(r.Ok, "request " + i + ": " + r.Error);
                }
                gate.Set();
                foreach (var t in threads) Assert.True(t.Join(TimeSpan.FromSeconds(30)));
                lock (errors) Assert.Empty(errors);
            }
            finally { gate.Set(); server.Dispose(); }
        }

        [Fact]
        public void Connections_whose_client_gave_up_are_let_go_when_the_client_reaches_its_limit()
        {
            var name = NewName();
            var gate = new ManualResetEventSlim(false);
            var waiting = 0;
            var server = StartServer(name, (req, _, _) =>
            {
                if (req.Count == 7) { Interlocked.Increment(ref waiting); gate.Wait(TimeSpan.FromSeconds(30)); }
                return Ok();
            }, _ => PeerLevel.Tray);
            try
            {
                // Four requests the handler holds; each client gives up after 1 s and closes its end, while its connection is still served.
                var errors = new Exception?[4];
                var threads = new List<Thread>();
                for (var i = 0; i < 4; i++)
                {
                    var n = i;
                    var t = new Thread(() => errors[n] = Record.Exception(() => TestClient(name).Send(new PipeRequest { Op = Ops.History, Count = 7 }, TimeSpan.FromSeconds(1))));
                    threads.Add(t);
                    t.Start();
                }
                foreach (var t in threads) Assert.True(t.Join(TimeSpan.FromSeconds(10)));
                foreach (var e in errors) Assert.IsType<TimeoutException>(Assert.IsType<AnswerLostException>(e).InnerException);   // written, never answered
                Assert.True(WaitFor(() => Volatile.Read(ref waiting) == 4, 10000));   // the handlers get there on their own threads

                // The handler still holds all four (the gate is closed), yet the same client is served: at its limit, the connections
                // whose client has closed its end are let go first.
                var r = TestClient(name).Send(new PipeRequest { Op = Ops.History, Count = 1 }, TimeSpan.FromSeconds(10));
                Assert.True(r.Ok, r.Error);
            }
            finally { gate.Set(); server.Dispose(); }
        }

        [Fact]
        public void A_client_that_writes_more_after_its_request_loses_its_unread_answer_and_its_place()
        {
            var name = NewName();
            var reports = new List<string>();
            var handled = 0;
            var big = new List<HistoryEntry>();
            for (var i = 0; i < 500; i++) big.Add(new HistoryEntry { Verdict = "v", Reason = new string('r', 200), TimeUtc = DateTime.UtcNow });
            var server = StartServer(name, (_, _, _) => { Interlocked.Increment(ref handled); return new PipeResponse { Ok = true, History = big }; },
                _ => PeerLevel.Tray, reports);
            var held = new List<NamedPipeClientStream>();
            try
            {
                for (var i = 0; i < 10; i++)
                {
                    var raw = OpenRaw(name);
                    held.Add(raw);   // never closed until the end
                    PipeFraming.Write(raw, Messages.Serialize(new PipeRequest { Op = Ops.History, Count = 500 }));
                    var expected = i + 1;
                    Assert.True(WaitFor(() => Volatile.Read(ref handled) == expected, 5000), "round " + i + " was not served");
                    Assert.True(WaitFor(() => BytesWaiting(raw) > 0, 5000));
                    raw.WriteByte(0);   // one byte more than its request
                    raw.Flush();
                    Assert.True(WaitFor(() => BytesWaiting(raw) == 0, 5000), "round " + i + ": the unread answer is still in the pipe");
                    Assert.IsAssignableFrom<IOException>(Record.Exception(() => PipeFraming.Read(raw, TimeSpan.FromSeconds(3))));
                }
                lock (reports) Assert.Empty(reports);
            }
            finally { foreach (var h in held) h.Dispose(); server.Dispose(); }
        }

        [Fact]
        public void A_client_that_leaves_before_being_connected_while_every_slot_is_held_never_frees_the_name()
        {
            var name = NewName();
            var reports = new List<string>();
            // The acceptor stops before waiting on the listener it creates once every slot is held (its 16th wait). The hook is given
            // to the constructor: set afterwards, the acceptor may already have passed its first wait and the count would be off by one.
            var waits = 0;
            var atWait = new ManualResetEventSlim(false);
            var go = new ManualResetEventSlim(false);
            var server = new FabxPipeServer(name, (_, _, _) => Ok(), _ => PeerLevel.Tray, m => { lock (reports) reports.Add(m); }, null, SddlForTests, () =>
            {
                if (Interlocked.Increment(ref waits) != FabxPipeServer.MaxInstances) return;
                atWait.Set();
                go.Wait(TimeSpan.FromSeconds(30));
            });
            server.MaxConnectionsPerClient = 100;   // every test client is this process
            var parked = new List<NamedPipeClientStream>();
            var stop = false;
            var stolen = 0;
            Thread? squatter = null;
            try
            {
                // Every slot held by a client that has its answer and keeps its end open.
                for (var i = 0; i < FabxPipeServer.MaxInstances - 1; i++)
                {
                    var raw = OpenRaw(name);
                    parked.Add(raw);
                    PipeFraming.Write(raw, Messages.Serialize(new PipeRequest { Op = Ops.History, Count = 1 }));
                    Assert.True(WaitFor(() => BytesWaiting(raw) > 0, 5000));
                }
                Assert.True(atWait.Wait(5000));

                // A client connects to the new listener before the acceptor waits on it, and leaves.
                OpenRaw(name).Dispose();

                // A foreign program tries, over and over, to be the first instance of the name. The acceptor's wait fails; with every slot
                // held, the replacement cannot be created yet; and right then every parked client closes at once.
                squatter = new Thread(() =>
                {
                    while (!Volatile.Read(ref stop))
                    {
                        var sa = new NativeMethods.SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<NativeMethods.SECURITY_ATTRIBUTES>() };
                        var h = NativeMethods.CreateNamedPipe(@"\\.\pipe\" + name, NativeMethods.PIPE_ACCESS_DUPLEX | NativeMethods.FILE_FLAG_FIRST_PIPE_INSTANCE,
                            NativeMethods.PIPE_TYPE_BYTE | NativeMethods.PIPE_WAIT, 1, 4096, 4096, 0, ref sa);
                        if (h != NativeMethods.InvalidHandleValue) { Interlocked.Increment(ref stolen); NativeMethods.CloseHandle(h); }
                    }
                });
                squatter.Start();
                go.Set();
                Thread.Sleep(20);   // the acceptor's wait has failed by now (the outcome does not depend on it)
                foreach (var p in parked) p.Dispose();
                parked.Clear();

                var r = TestClient(name).Send(new PipeRequest { Op = Ops.History, Count = 1 }, TimeSpan.FromSeconds(10));
                Assert.True(r.Ok, r.Error);
                Thread.Sleep(300);
                Volatile.Write(ref stop, true);
                squatter.Join();
                Assert.Equal(0, stolen);
                lock (reports) Assert.Empty(reports);
            }
            finally
            {
                Volatile.Write(ref stop, true);
                squatter?.Join();
                go.Set();
                foreach (var p in parked) p.Dispose();
                server.Dispose();
            }
        }

        [Fact]
        public void Long_polls_are_capped_across_all_clients_and_the_rest_are_answered_at_once()
        {
            var name = NewName();
            var gate = new ManualResetEventSlim(false);
            var waiting = 0;
            var immediate = 0;
            var server = StartServer(name, (req, _, _) =>
            {
                if (req.AfterVersion >= 0) { Interlocked.Increment(ref waiting); gate.Wait(TimeSpan.FromSeconds(20)); }
                else Interlocked.Increment(ref immediate);
                return new PipeResponse { Ok = true, Status = new EngineStatus { Version = 1 } };
            }, _ => PeerLevel.Tray);
            try
            {
                server.MaxPollsPerClient = 10;   // every test client is the same process: let the global cap be the one that applies
                server.MaxPollsTotal = 3;
                server.MaxConnectionsPerClient = 10;
                var errors = new List<Exception>();
                var threads = new List<Thread>();
                void StartPolls(int n)
                {
                    threads.Clear();
                    for (var i = 0; i < n; i++)
                    {
                        var t = new Thread(() => { try { TestClient(name).Send(new PipeRequest { Op = Ops.Status, AfterVersion = 5 }, TimeSpan.FromSeconds(30)); } catch (Exception e) { lock (errors) errors.Add(e); } });
                        threads.Add(t);
                        t.Start();
                    }
                }
                StartPolls(3);
                Assert.True(WaitFor(() => Volatile.Read(ref waiting) == 3, 10000));
                var clock = Stopwatch.StartNew();
                Assert.True(TestClient(name).Send(new PipeRequest { Op = Ops.Status, AfterVersion = 5 }, TimeSpan.FromSeconds(30)).Ok);
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
                Assert.Equal(1, Volatile.Read(ref immediate));
                gate.Set();
                foreach (var t in threads) Assert.True(t.Join(TimeSpan.FromSeconds(30)));
                lock (errors) Assert.Empty(errors);

                // Once those polls have ended the global count is back to zero: three new polls are all long polls again.
                gate.Reset();
                StartPolls(3);
                Assert.True(WaitFor(() => Volatile.Read(ref waiting) == 6, 10000));
                Assert.Equal(1, Volatile.Read(ref immediate));
                gate.Set();
                foreach (var t in threads) Assert.True(t.Join(TimeSpan.FromSeconds(30)));
                lock (errors) Assert.Empty(errors);
            }
            finally { gate.Set(); server.Dispose(); }
        }

        [Fact, Trait("Category", "RequiresAdmin")]
        public void The_public_constructor_with_the_real_sddl_is_owned_by_administrators_and_serves_a_production_client()
        {
            Elevation.RequireAdmin();
            var name = NewName();
            var server = new FabxPipeServer(name, (_, _, _) => Ok(), _ => PeerLevel.Tray, _ => { });
            try
            {
                // The production client (no test knob) accepts only SYSTEM or Administrators as the pipe's owner.
                var answer = new FabxPipeClient(name, ThisExe()).Send(new PipeRequest { Op = Ops.History, Count = 1 }, TimeSpan.FromSeconds(10));
                Assert.True(answer.Ok);
            }
            finally { server.Dispose(); }
        }

        [Fact]
        public void The_real_sddl_names_Administrators_as_owner_and_keeps_the_dacl()
        {
            var descriptor = new System.Security.AccessControl.RawSecurityDescriptor(PipeNames.Sddl);
            Assert.Equal("S-1-5-32-544", descriptor.Owner.Value);
            Assert.Equal("O:BA" + PipeNames.Dacl, PipeNames.Sddl);
            Assert.Equal("D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;0x12019b;;;AU)", PipeNames.Dacl);
        }

        [Fact, Trait("Category", "RequiresAdmin")]
        public void An_elevated_client_is_identified_as_elevated_in_every_check()
        {
            Elevation.RequireAdmin();
            var name = NewName();
            PeerInfo? seen = null;
            var server = StartServer(name, (_, peer, _) => { seen = peer; return Ok(); }, _ => PeerLevel.Tray);
            try
            {
                Assert.True(TestClient(name).Send(new PipeRequest { Op = Ops.History, Count = 1 }, TimeSpan.FromSeconds(10)).Ok);
                Assert.NotNull(seen);
                Assert.True(seen!.Elevated);   // process token, connection token and the enabled Administrators group all positive
                Assert.Equal(Process.GetCurrentProcess().Id, seen.Pid);
            }
            finally { server.Dispose(); }
        }

        [Fact]
        public void Status_views_with_default_dates_serialize_in_any_time_zone()
        {
            var status = new EngineStatus
            {
                Frozen = { new FrozenGroupView { Culprit = new MemberView(), Members = { new MemberView() } } },
                WithoutInternet = { new NetworkNoticeView() },
                Approvals = { new ApprovalView() },
                RecentAlerts = { new AlertView() },
            };
            var response = new PipeResponse { Ok = true, Status = status, History = new List<HistoryEntry> { new HistoryEntry() } };
            var back = Messages.ParseResponse(Messages.Serialize(response))!;
            Assert.Equal(DateTimeKind.Utc, back.Status!.LearningEndsUtc.Kind);
            Assert.Equal(DateTimeKind.Utc, back.Status.Frozen[0].FrozenUtc.Kind);
            Assert.Equal(DateTimeKind.Utc, back.Status.Frozen[0].Culprit.StartTimeUtc.Kind);
            Assert.Equal(DateTimeKind.Utc, back.Status.WithoutInternet[0].TimeUtc.Kind);
            Assert.Equal(DateTimeKind.Utc, back.Status.Approvals[0].CreatedUtc.Kind);
            Assert.Equal(DateTimeKind.Utc, back.Status.RecentAlerts[0].TimeUtc.Kind);
            Assert.Equal(DateTimeKind.Utc, back.History![0].TimeUtc.Kind);
            // A date set as unspecified or local also ends up UTC.
            Assert.Equal(DateTimeKind.Utc, new AlertView { TimeUtc = new DateTime(2026, 1, 1) }.TimeUtc.Kind);
            Assert.Equal(DateTimeKind.Utc, new AlertView { TimeUtc = DateTime.Now }.TimeUtc.Kind);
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

        /// <summary>Bytes the server has written to this client and it has not read yet.</summary>
        private static uint BytesWaiting(PipeStream pipe) =>
            NativeMethods.PeekNamedPipe(pipe.SafePipeHandle, IntPtr.Zero, 0, IntPtr.Zero, out var available, IntPtr.Zero) ? available : 0;

        private static PipeResponse ReadAnswer(Stream s)
        {
            var bytes = PipeFraming.Read(s, TimeSpan.FromSeconds(10));
            return Messages.ParseResponse(bytes)!;
        }
    }
}
