using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Fabx.Core.Config;
using Fabx.Core.Engine;
using Fabx.Core.Identity;
using Fabx.Core.State;
using Xunit;

namespace Fabx.Core.Tests
{
    /// <summary>
    /// A held open (decoy, or real file held by its oplock) is frozen on the ETW thread and identified on a pool: a padded 1 GB
    /// thief takes seconds to hash, and meanwhile the other holds ran out and a second thief read its file.
    /// </summary>
    public class HeldOpensTests
    {
        [Fact]
        public void While_one_program_is_identified_another_is_frozen_decided_and_released()
        {
            using var rig = new Rig();
            var slow = rig.Program(blocked: true);
            var other = rig.Program();
            rig.Open(slow, @"C:\cebo-a");
            var hold = rig.Open(other, @"C:\cebo-b");
            Assert.True(hold.Wait(1000), "the hold of the second program was not released");
            Assert.True(rig.WaitFor(() => rig.Pending(other), 1000), "the second program was not decided");
            Assert.Contains(other.Id, rig.FrozenPids());
            Assert.False(rig.Pending(slow));
        }

        [Fact]
        public void A_program_is_frozen_before_its_identification_ends()
        {
            using var rig = new Rig();
            var slow = rig.Program(blocked: true);
            rig.Open(slow, @"C:\cebo");
            Assert.True(rig.WaitFor(() => rig.FrozenPids().Contains(slow.Id), 1000));
            Assert.False(rig.Pending(slow));
            rig.Unblock();
            Assert.True(rig.WaitFor(() => rig.Pending(slow), 3000));
            Assert.Equal(1, rig.Suspends(slow));
        }

        [Fact]
        public void With_more_blocked_identifications_than_the_pool_the_next_program_is_still_frozen_at_once()
        {
            using var rig = new Rig();
            var slow = Enumerable.Range(0, 5).Select(_ => rig.Program(blocked: true)).ToList();
            var last = rig.Program(blocked: true);
            for (var i = 0; i < slow.Count; i++) rig.Open(slow[i], @"C:\cebo" + i);
            rig.Open(last, @"C:\cebo-last");
            Assert.True(rig.WaitFor(() => rig.FrozenPids().Contains(last.Id), 1000), "the sixth program was not pre-frozen");
        }

        [Fact]
        public void Many_opens_by_one_program_at_once_freeze_it_once()
        {
            using var rig = new Rig();
            var thief = rig.Program(blocked: true);
            var gate = new ManualResetEventSlim();
            var threads = Enumerable.Range(0, 50).Select(i => new Thread(() =>
            {
                gate.Wait();
                rig.Engine.OnHeldOpen(new DecoyOpened(thief.Id, DateTime.UtcNow, @"C:\cebo" + i, "cebo"));
            })
            { IsBackground = true }).ToList();
            threads.ForEach(t => t.Start());
            gate.Set();
            Thread.Sleep(500);
            rig.Unblock();
            Assert.All(threads, t => Assert.True(t.Join(5000)));
            Assert.True(rig.WaitFor(() => rig.Pending(thief), 3000));
            Thread.Sleep(300);
            Assert.Equal(1, rig.Suspends(thief));
            Assert.Equal(1, rig.Captures);
            lock (rig.Fake.Alerts) Assert.Single(rig.Fake.Alerts, a => a.Verdict == Verdict.Freeze);
            Assert.Single(rig.Engine.CurrentState.Pending.Select(p => p.GroupKey).Distinct());
        }

        [Fact]
        public void A_hold_ends_only_after_its_own_open_was_handled()
        {
            using var rig = new Rig();
            var slow = rig.Program(blocked: true);
            var frozen = rig.Program();
            const string decoy = @"C:\cebo";
            rig.Open(frozen, @"C:\otro");
            Assert.True(rig.WaitFor(() => rig.Pending(frozen), 3000));
            var hold = rig.Open(slow, decoy);
            // A later open of the same file, handled at once (its program is already frozen), must not let the first one go.
            rig.Open(frozen, decoy);
            Assert.False(hold.Wait(500), "the hold ended before its own open was handled");
            rig.Unblock();
            Assert.True(hold.Wait(2000));
        }

        [Fact]
        public void Disposing_resumes_the_programs_still_waiting_to_be_identified()
        {
            using var rig = new Rig();
            var slow = Enumerable.Range(0, 5).Select(_ => rig.Program(blocked: true)).ToList();
            for (var i = 0; i < slow.Count; i++) rig.Open(slow[i], @"C:\cebo" + i);
            Assert.True(rig.WaitFor(() => slow.All(p => rig.FrozenPids().Contains(p.Id)), 2000));
            rig.Engine.Dispose();
            rig.Engine.Dispose();   // idempotent
            Assert.All(slow, p => Assert.Equal(0, rig.Suspends(p)));
        }

        [Fact]
        public void A_pre_frozen_program_that_cannot_be_identified_is_resumed()
        {
            using var rig = new Rig();
            var p = rig.Program(unidentifiable: true);
            var hold = rig.Open(p, @"C:\cebo");
            Assert.True(hold.Wait(3000));
            Assert.True(rig.WaitFor(() => { lock (rig.Fake.Alerts) return rig.Fake.Alerts.Any(a => a.Verdict == Verdict.AlertOnly); }, 3000));
            Assert.Equal(1, rig.FrozenPids().Count(x => x == p.Id));
            Assert.Equal(0, rig.Suspends(p));
        }

        [Fact]
        public void A_program_whose_identification_throws_is_resumed()
        {
            using var rig = new Rig();
            var p = rig.Program();
            rig.Engine.Capture = (_, _) => throw new InvalidOperationException("boom");
            var hold = rig.Open(p, @"C:\cebo");
            Assert.True(hold.Wait(3000));
            Assert.True(rig.WaitFor(() => rig.FrozenPids().Contains(p.Id) && rig.Suspends(p) == 0, 3000));
        }

        // ---- starts of programs with an owner's exe name (an impostor lets the real files go) ----

        [Fact]
        public void While_one_impostor_is_identified_the_next_is_frozen_and_decided()
        {
            using var rig = new Rig();
            var slow = rig.Owner(blocked: true);
            var other = rig.Owner();
            rig.Start(slow);
            rig.Start(other);
            Assert.True(rig.WaitFor(() => rig.FrozenPids().Contains(other.Id), 1000), "the second impostor was not frozen");
            Assert.True(rig.WaitFor(() => rig.Resumes(other) == 1, 1000), "the second impostor was not decided");
            Assert.Equal(1, rig.Suspends(slow));
        }

        [Fact]
        public void An_impostor_is_frozen_before_the_real_files_are_let_go()
        {
            using var rig = new Rig();
            Assert.True(rig.Engine.IsRealFileHeld(rig.RealFile), "the real file was not held");
            var impostor = rig.Owner(blocked: true);
            bool? heldAtFreeze = null;
            rig.Fake.OnFreeze = _ => heldAtFreeze ??= rig.Engine.IsRealFileHeld(rig.RealFile);
            rig.Start(impostor);
            Assert.True(rig.WaitFor(() => rig.FrozenPids().Contains(impostor.Id), 1000));
            Assert.True(heldAtFreeze, "the files were let go before the impostor was frozen");
            Assert.True(rig.WaitFor(() => !rig.Engine.IsRealFileHeld(rig.RealFile), 1000));
            rig.Unblock();
            Assert.True(rig.WaitFor(() => rig.Engine.IsRealFileHeld(rig.RealFile), 3000), "the files were not held again");
        }

        [Fact]
        public void The_real_application_is_resumed_exactly_once()
        {
            using var rig = new Rig();
            var app = rig.Owner(genuine: true);
            rig.Start(app);
            Assert.True(rig.WaitFor(() => rig.Resumes(app) == 1, 3000));
            Thread.Sleep(300);
            Assert.Equal(1, rig.Resumes(app));
            Assert.Equal(0, rig.Suspends(app));
        }

        [Fact]
        public void Disposing_resumes_the_impostors_still_waiting()
        {
            using var rig = new Rig();
            var slow = Enumerable.Range(0, 5).Select(_ => rig.Owner(blocked: true)).ToList();
            foreach (var p in slow) rig.Start(p);
            Assert.True(rig.WaitFor(() => slow.All(p => rig.FrozenPids().Contains(p.Id)), 2000));
            rig.Engine.Dispose();
            Assert.All(slow, p => Assert.Equal(0, rig.Suspends(p)));
        }

        /// <summary>An engine with its pool, one thread playing the ETW pump, and helper programs.</summary>
        private sealed class Rig : IDisposable
        {
            private readonly ManualResetEventSlim _unblock = new();
            private readonly BlockingCollection<Action> _pump = new();
            private readonly List<Process> _programs = new();
            private readonly ConcurrentDictionary<int, bool> _blocked = new(), _unidentifiable = new();
            private int _captures;
            // A name of this test's own, so no other process on the machine counts as the application running.
            private readonly string _ownerExe = "FabxOwner-" + Guid.NewGuid().ToString("N") + ".exe";
            private readonly ConcurrentDictionary<int, bool> _genuine = new();
            private readonly List<string> _copies = new();

            /// <summary>The guarded file whose application is <see cref="Owner"/>.</summary>
            public string RealFile { get; } = TempFiles.NewPath("Login Data");

            public Rig()
            {
                File.WriteAllText(RealFile, "secret");
                var config = FabxConfig.SafeDefault();
                config.GuardedFiles.Add(new GuardedFileSpec { Path = RealFile, Label = "contrase\u00f1as de prueba", Owners = { new OwnerSpec { ExeName = _ownerExe, Signer = "Nadie" } } });
                (Engine, Fake) = FabxEngineTests.NewEngine(config: config, profile: TestDecoys.Profile("ana"));
                Engine.Capture = (pid, time) =>
                {
                    Interlocked.Increment(ref _captures);
                    if (_blocked.ContainsKey(pid)) _unblock.Wait(20000);
                    if (_unidentifiable.ContainsKey(pid)) return null;
                    var who = FabxEngineTests.StandardUser(pid, time);
                    return who is not null && _genuine.ContainsKey(pid) ? who with { Signature = new SignatureInfo(SignatureState.Valid, "Nadie") } : who;
                };
                Engine.GuardRealFilesWithoutStart();   // also tells the engine which programs own guarded files
                Engine.StartFilePool();
                new Thread(() => { foreach (var a in _pump.GetConsumingEnumerable()) a(); }) { IsBackground = true }.Start();
            }

            public FabxEngine Engine { get; }
            public FakeActions Fake { get; }
            public int Captures => Volatile.Read(ref _captures);

            public Process Program(bool blocked = false, bool unidentifiable = false)
            {
                var p = TestHelper.Start("wait");
                _programs.Add(p);
                if (blocked) _blocked[p.Id] = true;
                if (unidentifiable) _unidentifiable[p.Id] = true;
                Thread.Sleep(100);
                return p;
            }

            /// <summary>A program with the owner's exe name, from a folder the user can write to.</summary>
            public Process Owner(bool blocked = false, bool genuine = false)
            {
                var copy = Path.Combine(TempFiles.NewDir("descargas"), _ownerExe);
                File.Copy(TestHelper.Path, copy);
                _copies.Add(copy);
                var p = Process.Start(new ProcessStartInfo(copy, "wait") { UseShellExecute = false, CreateNoWindow = true })!;
                _programs.Add(p);
                if (blocked) _blocked[p.Id] = true;
                if (genuine) _genuine[p.Id] = true;
                Thread.Sleep(100);
                return p;
            }

            /// <summary>The "ETW process thread" reports the start.</summary>
            public void Start(Process p)
            {
                var started = DateTime.UtcNow;
                _pump.Add(() => Engine.OnProcessStarted(new ProcessStarted(p.Id, started, Process.GetCurrentProcess().Id), _ownerExe));
            }

            public int Resumes(Process p) { lock (Fake.Frozen) return Fake.Resumed.Count(x => x == p.Id); }

            /// <summary>The "ETW thread" reports the open; the returned event is set when the file's oplock hold would end.</summary>
            public ManualResetEventSlim Open(Process p, string decoy)
            {
                var done = new ManualResetEventSlim();
                var received = DateTime.UtcNow;
                new Thread(() => { Engine.OnHeldFileBreak(decoy, CancellationToken.None); done.Set(); }) { IsBackground = true }.Start();
                Thread.Sleep(20);
                _pump.Add(() => Engine.OnHeldOpen(new DecoyOpened(p.Id, received, decoy, "cebo")));
                return done;
            }

            public void Unblock() => _unblock.Set();

            public List<int> FrozenPids() { lock (Fake.Frozen) return Fake.Frozen.SelectMany(x => x).ToList(); }

            /// <summary>Suspensions of ours not undone.</summary>
            public int Suspends(Process p) { lock (Fake.Frozen) return Fake.Frozen.SelectMany(x => x).Count(x => x == p.Id) - Fake.Resumed.Count(x => x == p.Id); }

            public bool Pending(Process p)
            {
                lock (Engine.GateForTests) return Engine.CurrentState.Pending.Any(x => x.Pid == p.Id);
            }

            public bool WaitFor(Func<bool> condition, int ms) => SpinWait.SpinUntil(condition, ms);

            public void Dispose()
            {
                _unblock.Set();
                _pump.CompleteAdding();
                Engine.Dispose();
                foreach (var p in _programs) { try { p.Kill(); p.WaitForExit(5000); } catch (InvalidOperationException) { } p.Dispose(); }
                foreach (var copy in _copies) { try { File.Delete(copy); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
            }
        }
    }
}
