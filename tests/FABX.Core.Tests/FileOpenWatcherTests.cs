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

        private const string Secret = @"C:\Users\José Núñez\AppData\Roaming\Exodus\seed.seco";

        [Theory] // NTFS lets a path name the stream it opens: these all read the very same file, and Windows reports them as written
        [InlineData(@"C:\Users\José Núñez\AppData\Roaming\Exodus\seed.seco::$DATA")]
        [InlineData(@"C:\Users\José Núñez\AppData\Roaming\Exodus\SEED.SECO::$data")]
        [InlineData(@"C:\Users\José Núñez\AppData\Roaming\Exodus::$INDEX_ALLOCATION\seed.seco")]
        [InlineData(@"C:\Users\José Núñez\AppData\Roaming\Exodus:$I30:$INDEX_ALLOCATION\seed.seco")]
        [InlineData(@"C:\Users::$Index_Allocation\José Núñez\AppData:$i30:$index_allocation\Roaming\Exodus\seed.seco::$DATA")]
        [InlineData(@"C:\Users\José Núñez\AppData\Roaming\.\Exodus\..\Exodus\seed.seco")]
        [InlineData(@"C:/Users/José Núñez/AppData/Roaming/Exodus/seed.seco")]
        public void Another_spelling_of_a_watched_path_is_the_same_file(string spelling)
        {
            using var w = new FileOpenWatcher("FABX-Test-" + Guid.NewGuid().ToString("N"));
            w.SetWatched(new[] { Secret });
            Assert.Equal(Secret, w.Lookup(spelling));
        }

        [Theory] // another stream of the file (Windows' "downloaded from the internet" mark) is not its contents
        [InlineData(@"C:\Users\José Núñez\AppData\Roaming\Exodus\seed.seco:Zone.Identifier")]
        [InlineData(@"C:\Users\José Núñez\AppData\Roaming\Exodus\seed.seco:Zone.Identifier:$DATA")]
        [InlineData(@"C:\Users\José Núñez\AppData\Roaming\Exodus::$INDEX_ALLOCATION")]
        [InlineData(@"C:\Users\José Núñez\AppData\Roaming\Exodus\seed.seco2::$DATA")]
        [InlineData(@"D:\Users\José Núñez\AppData\Roaming\Exodus\seed.seco")]
        [InlineData(@"C:")]
        [InlineData(@"C")]
        [InlineData(@":")]
        [InlineData(@"\\server\share\seed.seco")]
        [InlineData(@"\Device\Mup\server\share:x\seed.seco")]
        public void What_is_not_a_watched_file_is_not_reported(string path)
        {
            using var w = new FileOpenWatcher("FABX-Test-" + Guid.NewGuid().ToString("N"));
            w.SetWatched(new[] { Secret });
            Assert.Null(w.Lookup(path));
        }

        [Fact]
        public void A_file_of_a_watched_folder_is_reported_with_its_plain_path()
        {
            const string folder = @"C:\Users\José Núñez\AppData\Roaming\discord\Local Storage\leveldb";
            using var w = new FileOpenWatcher("FABX-Test-" + Guid.NewGuid().ToString("N"));
            w.SetWatched(Array.Empty<string>(), new[] { folder });
            Assert.Equal(folder + @"\000123.ldb", w.Lookup(folder + @"::$INDEX_ALLOCATION\000123.ldb::$DATA"));
            Assert.Null(w.Lookup(folder + @"\000123.ldb:other"));
            Assert.Null(w.Lookup(folder));
        }

        /// <summary>Every way a program without privileges has to open a file it may read; found by measuring what Windows reports for each.</summary>
        [Theory, Trait("Category", "RequiresAdmin")]
        [InlineData("contents stream")]
        [InlineData("folder index")]
        [InlineData("folder named index")]
        [InlineData("short name")]
        [InlineData("volume guid")]
        [InlineData("device")]
        [InlineData("junction")]
        [InlineData("drive letter of its own")]
        [InlineData("relative")]
        [InlineData("file number")]
        [InlineData("hard link")]
        public void An_unusual_way_of_opening_a_watched_file_is_reported(string way)
        {
            Elevation.RequireAdmin();
            var f = TempFiles.NewFile(@"José Núñez\Exodus wallet\seed phrase.seco");
            var folder = Path.GetDirectoryName(f)!;
            var name = Path.GetFileName(f);
            var beside = Path.GetDirectoryName(folder)!;
            var root = Path.GetPathRoot(f)!;
            var letter = "";
            var (how, what) = way switch
            {
                "contents stream" => ("win32", f + "::$DATA"),
                "folder index" => ("win32", folder + @"::$INDEX_ALLOCATION\" + name),
                "folder named index" => ("win32", folder + @":$I30:$INDEX_ALLOCATION\" + name),
                "short name" => ("win32", OtherPaths.Short(f)),
                "volume guid" => ("win32", OtherPaths.VolumeOf(root) + f.Substring(root.Length)),
                "device" => ("win32", @"\\?\GLOBALROOT" + OtherPaths.DeviceOf(root) + f.Substring(root.Length - 1)),
                "junction" => ("win32", Path.Combine(OtherPaths.Junction(Path.Combine(beside, "junction"), folder), name)),
                "drive letter of its own" => ("win32", (letter = OtherPaths.Subst(folder)) + @"\" + name),
                "relative" => ("relative", f),
                "file number" => ("id", root + "|" + OtherPaths.NumberOf(f)),
                "hard link" => ("link", f + "|" + Path.Combine(beside, "link")),
                _ => throw new ArgumentOutOfRangeException(nameof(way)),
            };
            try
            {
                var got = new BlockingCollection<FileOpenEvent>();
                using var w = new FileOpenWatcher("FABX-Test-" + Guid.NewGuid().ToString("N"));
                w.SetWatched(new[] { f }); w.FileOpened += got.Add; w.Start(); Thread.Sleep(500);
                using var p = TestHelper.Start("open-as", how, what); p.WaitForExit();
                Assert.Equal(0, p.ExitCode);   // it did read the file
                Assert.True(TryTakeFor(got, p.Id, TimeSpan.FromSeconds(2), out var e), "not reported: " + what);
                Assert.Equal(f, e!.Path, StringComparer.OrdinalIgnoreCase);
            }
            finally
            {
                if (letter.Length > 0) OtherPaths.Unsubst(letter);
            }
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
