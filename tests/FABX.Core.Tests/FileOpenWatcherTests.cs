using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using Fabx.Core.Watching;
using Xunit;

namespace Fabx.Core.Tests
{
    public class FileOpenWatcherTests
    {
        [Fact, Trait("Category", "RequiresAdmin")] // Review Focus 5
        public void Reports_who_opened_a_watched_file_with_spanish_path()
        {
            Elevation.RequireAdmin();
            var f = TempFiles.NewFile(@"José Núñez\AppData\Roaming\Exodus\seed.seco");
            var got = new BlockingCollection<FileOpenEvent>();
            using var w = new FileOpenWatcher("FABX-Test-" + Guid.NewGuid().ToString("N"));
            w.SetWatched(new[] { f }); w.FileOpened += got.Add; w.Start(); Thread.Sleep(500);
            using var p = TestHelper.Start("open", f, TempFiles.NewPath()); p.WaitForExit();
            Assert.True(TryTakeFor(got, p.Id, TimeSpan.FromSeconds(2), out var e));
            Assert.Equal(f, e!.Path, StringComparer.OrdinalIgnoreCase);
        }

        [Fact, Trait("Category", "RequiresAdmin")]
        public void Ignores_unwatched_files_and_its_own_opens()
        {
            Elevation.RequireAdmin();
            var watched = TempFiles.NewFile("watched.txt"); var other = TempFiles.NewFile("other.txt");
            var got = new BlockingCollection<FileOpenEvent>();
            using var w = new FileOpenWatcher("FABX-Test-" + Guid.NewGuid().ToString("N"));
            w.SetWatched(new[] { watched }); w.FileOpened += got.Add; w.Start(); Thread.Sleep(500);
            File.ReadAllBytes(watched);   // our own process
            using var p = TestHelper.Start("open", other, TempFiles.NewPath()); p.WaitForExit();
            Assert.False(got.TryTake(out _, 1000));
        }

        [Fact]
        public void Can_be_disposed_twice()
        {
            var w = new FileOpenWatcher("FABX-Test-" + Guid.NewGuid().ToString("N"));
            w.Dispose(); w.Dispose();
        }

        [Fact] // watched paths are compared in full form and without case
        public void Matching_is_case_insensitive_and_normalized()
        {
            using var w = new FileOpenWatcher("FABX-Test-" + Guid.NewGuid().ToString("N"));
            w.SetWatched(new[] { @"C:\Users\José Núñez\AppData\..\AppData\Roaming\x.dat", "bad\0path" });
            Assert.True(w.IsWatched(@"c:\users\JOSÉ NÚÑEZ\appdata\roaming\X.DAT"));
            Assert.False(w.IsWatched(@"C:\Users\José Núñez\AppData\Roaming\y.dat"));
            Assert.False(w.IsWatched(""));
        }

        [Fact] // review #7: files created after start inside a watched folder are reported too
        public void Files_in_watched_folders_are_reported()
        {
            using var w = new FileOpenWatcher("FABX-Test-" + Guid.NewGuid().ToString("N"));
            w.SetWatched(new[] { @"C:\x\one.dat" }, new[] { @"C:\Users\José Núñez\AppData\Roaming\discord\Local Storage\leveldb" });
            Assert.True(w.IsWatched(@"C:\Users\JOSÉ NÚÑEZ\AppData\Roaming\discord\Local Storage\leveldb\000123.ldb"));
            Assert.False(w.IsWatched(@"C:\Users\José Núñez\AppData\Roaming\discord\Local Storage\leveldb\sub\x.ldb"));   // not recursive
            Assert.True(w.IsWatched(@"C:\x\one.dat"));
        }

        private static bool TryTakeFor(BlockingCollection<FileOpenEvent> got, int pid, TimeSpan timeout, out FileOpenEvent? e)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
                if (got.TryTake(out e, 50) && e.Pid == pid) return true;
            e = null;
            return false;
        }
    }
}
