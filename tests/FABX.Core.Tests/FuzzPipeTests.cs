using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.Principal;
using System.Text;
using Fabx.Core.Engine;
using Fabx.Core.Ipc;
using Xunit;

namespace Fabx.Core.Tests
{
    public class FuzzPipeTests
    {
        private static readonly string[] Operations =
            { Ops.Status, Ops.History, Ops.CloseGroup, Ops.KeepBlocked, Ops.CloseProgram, Ops.RemoveApproval, Ops.ReleaseGroup, Ops.AllowNetwork };

        private static byte[] Body(Random r)
        {
            var request = new PipeRequest
            {
                Op = r.Next(6) == 0 ? r.Pick("", "STATUS", "status ", "shutdown", "history\0", new string('o', 5000)) : r.Pick(Operations),
                Id = r.Pick(null, "", "a1", "ñ", new string('i', 10_000)),
                WholeFolder = r.Next(2) == 0,
                ExpectedPath = r.Pick(null, @"C:\x.exe", "\0"),
                AfterVersion = r.Pick(-1L, 0, long.MaxValue, long.MinValue),
                Count = r.Pick(0, 1, 500, 501, -1, int.MaxValue, int.MinValue),
            };
            var real = Messages.Serialize(request);
            switch (r.Next(6))
            {
                case 0: return r.Bytes(r.Next(1, 600));
                case 1: return real.Take(r.Next(1, real.Length)).ToArray();
                case 2: return r.Damage(real);
                case 3:
                case 4:
                    var json = Json.Parse(Encoding.UTF8.GetString(real));
                    for (var n = r.Next(1, 4); n > 0; n--) json.Mutate(r, newValues: true);
                    return Encoding.UTF8.GetBytes(json.ToString());
                default: return real;
            }
        }

        [Fact]
        public void Parsing_random_and_damaged_messages_never_throws()
        {
            var response = Messages.Serialize(new PipeResponse
            {
                Ok = true,
                Error = "x",
                Status = new EngineStatus { Version = 3 },
                History = new List<HistoryEntry> { new() { TimeUtc = DateTime.UtcNow, Verdict = "Log", Reason = "r" } },
            });
            var text = Encoding.UTF8.GetString(response);
            Fuzz.ForEachSeed(new[] { 1, 2, 3, 4 }, (r, input) =>
            {
                for (var i = 0; i < 400; i++)
                {
                    var bytes = Body(r);
                    if (r.Next(2) == 0)
                    {
                        var json = Json.Parse(text);
                        for (var n = r.Next(1, 4); n > 0; n--) json.Mutate(r, newValues: true);
                        bytes = r.Next(3) == 0 ? r.Damage(response) : Encoding.UTF8.GetBytes(json.ToString());
                    }
                    input(Encoding.UTF8.GetString(bytes));
                    Messages.ParseRequest(bytes);
                    Messages.ParseResponse(bytes);
                }
            });
        }

        [Fact]
        public void Parsing_very_deep_messages_does_not_crash()
        {
            var deep = new string('[', 400_000) + new string(']', 400_000);
            foreach (var text in new[] { deep, "{\"x\":" + deep + "}", "{\"op\":" + deep + "}", "{\"history\":" + deep + "}", "{\"status\":{\"frozen\":" + deep + "}}", new string('{', 900_000) })
            {
                Messages.ParseRequest(Encoding.UTF8.GetBytes(text));
                Messages.ParseResponse(Encoding.UTF8.GetBytes(text));
            }
        }

        /// <summary>One raw connection: what the server says, or null when it closes without a word (or we leave).</summary>
        private static PipeResponse? Exchange(string name, byte[] wire, bool leave)
        {
            using var pipe = new NamedPipeClientStream(".", name, PipeAccessRights.ReadData | PipeAccessRights.WriteData,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Identification, HandleInheritability.None);
            pipe.Connect(5000);
            try
            {
                var write = pipe.WriteAsync(wire, 0, wire.Length);
                Assert.True(write.Wait(5000) || leave, "the server does not take the message");
                if (leave) return null;
                var response = Messages.ParseResponse(PipeFraming.Read(pipe, TimeSpan.FromSeconds(10)));
                Assert.NotNull(response);
                return response;
            }
            // The server answers a bad length and closes without reading the rest, so our write can fail.
            catch (IOException) { return null; }
            catch (AggregateException e) when (e.InnerException is IOException) { return null; }
        }

        private static byte[] Framed(int length, byte[] body) => BitConverter.GetBytes(length).Concat(body).ToArray();

        /// <summary>A test pipe name, never FABX's own.</summary>
        [Fact]
        public void The_server_survives_bad_requests_and_keeps_serving()
        {
            var name = "FABX-Test-" + Guid.NewGuid().ToString("N");
            var reports = new List<string>();
            var handled = 0;
            var sid = WindowsIdentity.GetCurrent().User!.Value;
            using var server = new FabxPipeServer(name, (request, _, _) =>
            {
                if (!Operations.Contains(request.Op)) throw new InvalidOperationException("unknown operation reached the handler");
                handled++;
                return new PipeResponse { Ok = true };
            }, _ => PeerLevel.Elevated, m => { lock (reports) reports.Add(m); }, null, PipeNames.Dacl + "(A;;GA;;;" + sid + ")");
            Assert.True(server.WaitUntilListening(TimeSpan.FromSeconds(10)));
            var client = new FabxPipeClient(name, Process.GetCurrentProcess().MainModule!.FileName, sid);
            var good = new PipeRequest { Op = Ops.History, Count = 1 };
            var refused = 0;

            Fuzz.ForEachSeed(new[] { 1, 2, 3 }, (r, input) =>
            {
                for (var i = 0; i < 40; i++)
                {
                    var body = Body(r);
                    var kind = r.Next(12);
                    var wire = kind switch
                    {
                        0 => Framed(r.Pick(0, -1, int.MinValue, int.MaxValue, PipeFraming.MaxMessageBytes + 1), body),
                        1 => r.Bytes(r.Next(1, 4)),                                                   // not even a length
                        2 => Framed(body.Length + r.Next(1, 100), body),                              // less than announced
                        3 => Framed(Math.Max(1, body.Length - r.Next(1, 20)), body),                  // more than announced
                        4 when r.Next(8) == 0 => Framed(PipeFraming.MaxMessageBytes, Enumerable.Repeat((byte)'[', PipeFraming.MaxMessageBytes).ToArray()),
                        _ => Framed(body.Length, body),
                    };
                    // An unfinished message makes the server wait 5 s for the rest: the client leaves instead.
                    var leave = kind is 1 or 2 || r.Next(15) == 0;
                    input($"kind {kind}, {wire.Length} bytes: {Encoding.UTF8.GetString(wire, 0, Math.Min(wire.Length, 300))}");
                    if (Exchange(name, wire, leave) is { Ok: false }) refused++;
                    if (i % 20 == 19) Assert.True(client.Send(good, TimeSpan.FromSeconds(10)).Ok);
                }
            });

            Assert.True(client.Send(good, TimeSpan.FromSeconds(10)).Ok);
            Assert.True(refused > 10 && handled > 5, $"refused {refused}, handled {handled}");
            lock (reports) Assert.Empty(reports);
        }
    }
}
