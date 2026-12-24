using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Fabx.Core.Freezing;
using Fabx.Core.Identity;
using Xunit;

namespace Fabx.Core.Tests
{
    public class ProcessFreezerTests
    {
        [Fact]
        public void Suspended_helper_stops_ticking_and_resumes()
        {
            var file = TempFiles.NewPath();
            using var p = TestHelper.Start("tick", file);
            try
            {
                int Lines() => File.Exists(file) ? TempFiles.ReadAllLinesShared(file).Length : 0;
                Assert.True(SpinWait.SpinUntil(() => Lines() > 0, 15000), "the helper never started ticking");
                Assert.True(Suspension.Suspend(p));
                Thread.Sleep(50); // a write in flight may still land
                var frozenCount = TempFiles.ReadAllLinesShared(file).Length;
                Thread.Sleep(300);
                Assert.Equal(frozenCount, TempFiles.ReadAllLinesShared(file).Length);
                Assert.True(ProcessFreezer.Resume(p.Id));
                Assert.True(SpinWait.SpinUntil(() => Lines() > frozenCount, 15000), "the helper did not go on after the resume");
            }
            finally { p.Kill(); }
        }

        [Fact] // a reused PID is another program: only the process that was decided on is frozen
        public void Suspend_with_a_wrong_start_time_does_not_suspend_the_process()
        {
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(300);
                var start = p.StartTime.ToUniversalTime();
                Assert.False(ProcessFreezer.Suspend(p.Id, start.AddMinutes(5)));
                Assert.False(ProcessFreezer.Suspend(p.Id, start.AddMinutes(-5)));
                Assert.False(Suspension.HasSuspendedThread(p));
                Assert.True(ProcessFreezer.Suspend(p.Id, start));
                Assert.True(Suspension.IsFrozen(p));
            }
            finally { ProcessFreezer.Resume(p.Id); p.Kill(); }
        }

        private static bool IsFrozen(int pid, DateTime start) => new FrozenWatch().RunningAgain(new[] { new ProcessKey(pid, start) }).Count == 0;

        [Fact] // somebody else's NtResumeProcess is noticed; a process that is gone or another one with that PID is not "woken"
        public void Only_the_same_live_process_that_runs_again_counts_as_woken()
        {
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(300);
                var start = p.StartTime.ToUniversalTime();
                Assert.True(Suspension.Suspend(p));
                Assert.True(IsFrozen(p.Id, start));
                Assert.True(IsFrozen(p.Id, start.AddMinutes(5)));   // not the process that was frozen: nothing proves it was woken
                ProcessFreezer.Resume(p.Id);                                        // what any program of the same user can do
                Assert.False(IsFrozen(p.Id, start));
                Assert.True(IsFrozen(p.Id, start.AddMinutes(5)));
            }
            finally { ProcessFreezer.Resume(p.Id); p.Kill(); }
            p.WaitForExit();
            Assert.True(IsFrozen(p.Id, p.StartTime.ToUniversalTime()));   // gone
        }

        // ---- a program with a lot going on: Windows' thread pool makes it new threads although it is frozen ----

        /// <summary>A helper whose thread pool always has more to do than threads; <paramref name="done"/> reads how many jobs have started.</summary>
        private static Process Busy(out Func<int> done)
        {
            var file = TempFiles.NewPath("busy.txt");
            int Read()
            {
                for (var i = 0; i < 50; i++)
                {
                    try { if (File.Exists(file) && int.TryParse(File.ReadAllText(file), out var n)) return n; }
                    catch (IOException) { }
                    Thread.Sleep(5);
                }
                return 0;
            }
            var p = TestHelper.Start("busy", file);
            Assert.True(SpinWait.SpinUntil(() => Read() >= 15, 15000), "the busy helper did not get going");
            done = Read;
            return p;
        }

        [Fact]
        public void A_frozen_program_gets_no_new_threads_that_run_and_nobody_is_blamed_for_them()
        {
            using var p = Busy(out var done);
            try
            {
                Assert.True(Suspension.Suspend(p));
                Thread.Sleep(200);
                var before = done();
                var watch = new FrozenWatch();
                var key = new[] { new ProcessKey(p.Id, p.StartTime.ToUniversalTime()) };
                for (var i = 0; i < 10; i++)
                {
                    Assert.False(Suspension.HasRunningThread(p), "a thread runs");
                    Assert.Empty(watch.RunningAgain(key));
                    Thread.Sleep(200);
                }
                Assert.Equal(before, done());
                Assert.True(ProcessFreezer.ResumeFully(p.Id, key[0].StartUtc));   // "Es mío": it goes on as if nothing had happened
                Assert.True(SpinWait.SpinUntil(() => done() > before + 5, 10000), "it did not go on");
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void Another_program_cannot_wake_a_frozen_one_and_is_noticed()
        {
            using var p = Busy(out var done);
            try
            {
                Assert.True(Suspension.Suspend(p));
                Thread.Sleep(200);
                var watch = new FrozenWatch();
                var key = new[] { new ProcessKey(p.Id, p.StartTime.ToUniversalTime()) };
                Assert.Empty(watch.RunningAgain(key));
                var before = done();
                using (var waker = TestHelper.Start("resume", p.Id.ToString())) Assert.True(waker.WaitForExit(10000));
                Assert.Equal(key, watch.RunningAgain(key));   // at once, although it has used no CPU
                Assert.Equal(key, watch.RunningAgain(key));   // and the second look agrees
                Thread.Sleep(500);
                Assert.Equal(before, done());                 // it never ran
                Assert.True(ProcessFreezer.Kill(p.Id, key[0].StartUtc));
            }
            finally { if (!p.HasExited) p.Kill(); }
        }

        /// <summary>
        /// A busy helper that is only suspended, as when the service that held it ends, and to which Windows has given new threads since. It
        /// does not when a worker of the pool was free at that moment (the work waits for that one, which is stopped): then with another helper.
        /// </summary>
        private static Process SuspendedWithNewThreads(out Func<int> done)
        {
            for (var attempt = 0; attempt < 12; attempt++)
            {
                var p = Busy(out done);
                Assert.True(Suspension.Suspend(p));
                FreezeHold.RemoveAll(p.Id);
                if (SpinWait.SpinUntil(() => Suspension.HasRunningThread(p), 1500)) return p;
                p.Kill();
                p.Dispose();
            }
            throw new InvalidOperationException("Windows gave no new threads to any of 12 suspended helpers");
        }

        [Fact] // the service was restarted: what it held is only suspended, and new threads ran in the meantime
        public void A_program_that_was_only_suspended_is_stopped_whole_again_and_not_taken_for_woken()
        {
            using var p = SuspendedWithNewThreads(out var done);
            try
            {
                var watch = new FrozenWatch();
                var key = new[] { new ProcessKey(p.Id, p.StartTime.ToUniversalTime()) };
                Assert.Empty(watch.RunningAgain(key));
                Thread.Sleep(200);
                var before = done();
                for (var i = 0; i < 5; i++)
                {
                    Assert.False(Suspension.HasRunningThread(p), "a thread runs");
                    Assert.Empty(watch.RunningAgain(key));
                    Thread.Sleep(200);
                }
                Assert.Equal(before, done());
                Assert.True(ProcessFreezer.ResumeFully(p.Id, key[0].StartUtc));
                Assert.True(SpinWait.SpinUntil(() => done() > before + 5, 10000), "it did not go on");
            }
            finally { p.Kill(); }
        }

        [Fact] // frozen while it was identified, and again by the decision: each one is undone on its own
        public void It_stays_held_until_the_last_suspension_is_undone()
        {
            using var p = Busy(out var done);
            try
            {
                Assert.True(Suspension.Suspend(p));
                Assert.True(Suspension.Suspend(p));
                Assert.True(ProcessFreezer.Resume(p.Id));
                Thread.Sleep(200);
                var before = done();
                Thread.Sleep(1000);
                Assert.Equal(before, done());
                Assert.True(ProcessFreezer.Resume(p.Id));
                Assert.True(SpinWait.SpinUntil(() => done() > before + 5, 10000), "it did not go on");
            }
            finally { p.Kill(); }
        }

        [Fact] // Review Focus 2
        public void Suspend_system_process_returns_false()
        {
            Assert.False(ProcessFreezer.Suspend(4, DateTime.UtcNow));
        }

        [Fact]
        public void Suspend_missing_pid_returns_false()
        {
            Assert.False(ProcessFreezer.Suspend(FindUnusedPid(), DateTime.UtcNow));
        }

        [Fact]
        public void Enabling_a_privilege_the_token_lacks_returns_false()
        {
            // Standard tokens never hold SeTcbPrivilege ("act as part of the operating system").
            if (!Elevation.IsElevated()) Assert.False(Fabx.Core.Native.Privileges.Enable("SeTcbPrivilege"));
            Assert.True(Fabx.Core.Native.Privileges.Enable("SeChangeNotifyPrivilege")); // held by every token
        }

        [Fact]
        public void Freezer_refuses_explorer()
        {
            var explorer = Process.GetProcessesByName("explorer").FirstOrDefault();
            if (explorer is null) return;   // no shell (CI): nothing to check
            var frozen = Suspension.Suspend(explorer);
            if (frozen) ProcessFreezer.Resume(explorer.Id);   // never leave the real desktop frozen, even when this test fails
            Assert.False(frozen);
        }

        [Fact] // a stealer that names itself explorer.exe outside the Windows folder is still frozen
        public void Freezer_freezes_a_fake_explorer()
        {
            var dir = TempFiles.NewDir("fake-shell");
            var fake = System.IO.Path.Combine(dir, "explorer.exe");
            System.IO.File.Copy(TestHelper.Path, fake);
            using var p = Process.Start(new ProcessStartInfo(fake, "wait") { UseShellExecute = false, CreateNoWindow = true })!;
            try
            {
                Thread.Sleep(200);
                Assert.True(Suspension.Suspend(p));
                Assert.True(ProcessFreezer.Resume(p.Id));
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void ResumeFully_thaws_a_process_suspended_twice()
        {
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(150);
                Assert.True(Suspension.Suspend(p));
                Assert.True(Suspension.Suspend(p));
                Assert.True(ProcessFreezer.IsFrozen(p.Id));
                Assert.True(ProcessFreezer.Resume(p.Id));
                Assert.True(ProcessFreezer.IsFrozen(p.Id));   // one resume is not enough
                Assert.True(ProcessFreezer.ResumeFully(p.Id, StartOf(p)));
                Assert.False(ProcessFreezer.IsFrozen(p.Id));
                Assert.False(Suspension.IsFrozen(p));
            }
            finally { ProcessFreezer.ResumeFully(p.Id, StartOf(p)); p.Kill(); }
        }

        [Fact] // an exited process has nothing left to thaw; one that was never there is not "thawed"
        public void ResumeFully_of_an_exited_process_is_true_and_of_a_missing_pid_is_false()
        {
            using var held = new System.Diagnostics.Process { StartInfo = { FileName = TestHelper.Path, Arguments = "wait", UseShellExecute = false, CreateNoWindow = true } };
            held.Start();
            try
            {
                var start = StartOf(held);
                var handle = held.SafeHandle;   // keeps the PID valid after exit
                Assert.True(Suspension.Suspend(held));
                held.Kill(); held.WaitForExit();
                Assert.True(ProcessFreezer.ResumeFully(held.Id, start));
                Assert.False(ProcessFreezer.IsFrozen(held.Id));
                Assert.False(ProcessFreezer.ResumeFully(FindUnusedPid(), start));
                GC.KeepAlive(handle);
            }
            finally { if (!held.HasExited) held.Kill(); }
        }

        [Fact]
        public void Kill_ends_a_frozen_process_with_code_1()
        {
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(150);
                Assert.True(Suspension.Suspend(p));
                Assert.True(ProcessFreezer.Kill(p.Id, StartOf(p)));
                Assert.True(p.HasExited);   // Kill waits for the process to be gone: its exe can then be moved
                Assert.True(p.WaitForExit(5000));
                Assert.Equal(1, p.ExitCode);
            }
            finally { try { p.Kill(); } catch (System.InvalidOperationException) { } }
        }

        [Fact] // never calls Kill on the real explorer: a failing test must not take the desktop down
        public void Kill_never_touches_explorer_or_fabx()
        {
            Assert.False(ProcessFreezer.Kill(4, DateTime.UtcNow));
            Assert.False(ProcessFreezer.Kill(Process.GetCurrentProcess().Id, DateTime.UtcNow));
            var explorer = Process.GetProcessesByName("explorer").FirstOrDefault();
            if (explorer is not null) Assert.True(ProcessFreezer.IsProtected(explorer.Id));   // the check Kill and Suspend share
            using var p = TestHelper.Start("wait");
            try { Assert.False(ProcessFreezer.IsProtected(p.Id)); }
            finally { p.Kill(); }
        }

        private static DateTime StartOf(Process p) => ProcessIdentity.StartTimeOf(p.Id)!.Value;

        [Fact] // a reused PID: the start time is checked on the handle that acts
        public void ResumeFully_and_Kill_refuse_a_process_that_started_at_another_time()
        {
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(150);
                Assert.True(Suspension.Suspend(p));
                var other = StartOf(p).AddMinutes(-5);
                Assert.False(ProcessFreezer.ResumeFully(p.Id, other));
                Assert.False(ProcessFreezer.Kill(p.Id, other));
                Assert.True(ProcessFreezer.IsFrozen(p.Id));
                Assert.False(p.HasExited);
            }
            finally { ProcessFreezer.ResumeFully(p.Id, StartOf(p)); p.Kill(); }
        }

        private static int FindUnusedPid()
        {
            var used = Process.GetProcesses().Select(x => x.Id).ToHashSet();
            var pid = 99_996;
            while (used.Contains(pid)) pid += 4;
            return pid;
        }
    }
}
