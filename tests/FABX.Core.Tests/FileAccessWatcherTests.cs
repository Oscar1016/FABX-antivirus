using System;
using System.Collections.Concurrent;
using Fabx.Core.Auditing;
using Xunit;

namespace Fabx.Core.Tests
{
    public class FileAccessWatcherTests
    {
        [Fact, Trait("Category", "RequiresAdmin")]
        public void Reports_helper_reading_audited_file_with_its_pid()
        {
            Elevation.RequireAdmin();
            var original = AuditPolicy.GetFileSystem();
            var f = TempFiles.NewFile(@"José Núñez\Login Data"); // Review Focus 5
            try
            {
                AuditPolicy.SetFileSystem(original | AuditSetting.Success);
                FileAuditRule.AddReadAudit(f);
                var got = new BlockingCollection<FileAccessEvent>();
                using var w = new FileAccessWatcher(new[] { f });
                w.FileAccessed += got.Add;
                w.Start();

                using var p = TestHelper.Start("open", f, TempFiles.NewPath());
                p.WaitForExit();

                Assert.True(got.TryTake(out var e, TimeSpan.FromSeconds(3)), "no audit event within 3 s");
                Assert.Equal(p.Id, e!.Pid);
                Assert.Equal(f, e.ObjectPath, StringComparer.OrdinalIgnoreCase);
                Assert.EndsWith("FABX.TestHelper.exe", e.ProcessName, StringComparison.OrdinalIgnoreCase);
                Assert.True(e.ReceivedUtc >= e.LoggedUtc.AddSeconds(-1));
            }
            finally
            {
                FileAuditRule.RemoveReadAudit(f);
                AuditPolicy.SetFileSystem(original);
            }
        }

        [Fact, Trait("Category", "RequiresAdmin")]
        public void Ignores_files_that_are_not_watched()
        {
            Elevation.RequireAdmin();
            var original = AuditPolicy.GetFileSystem();
            var watched = TempFiles.NewFile("watched.txt");
            var other = TempFiles.NewFile("other.txt");
            try
            {
                AuditPolicy.SetFileSystem(original | AuditSetting.Success);
                FileAuditRule.AddReadAudit(other);
                var got = new BlockingCollection<FileAccessEvent>();
                using var w = new FileAccessWatcher(new[] { watched });
                w.FileAccessed += got.Add;
                w.Start();

                using var p = TestHelper.Start("open", other, TempFiles.NewPath());
                p.WaitForExit();
                Assert.False(got.TryTake(out _, TimeSpan.FromSeconds(1.5)));
            }
            finally
            {
                FileAuditRule.RemoveReadAudit(other);
                AuditPolicy.SetFileSystem(original);
            }
        }
    }
}
