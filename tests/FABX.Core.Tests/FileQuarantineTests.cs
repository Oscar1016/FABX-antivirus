using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using Fabx.Core.Quarantine;
using Xunit;

namespace Fabx.Core.Tests
{
    public class FileQuarantineTests
    {
        private static string ShaOf(string path) => BitConverter.ToString(SHA256.Create().ComputeHash(File.ReadAllBytes(path))).Replace("-", "");

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateHardLink(string newName, string existing, IntPtr securityAttributes);

        [Fact]
        public void Moves_a_regular_file_and_keeps_its_bytes()
        {
            var file = TempFiles.NewFile("virus.exe", "contenido del programa");
            var sha = ShaOf(file);
            var dir = TempFiles.NewDir("cuarentena");
            var outcome = FileQuarantine.Move(file, sha, dir);
            Assert.Equal(QuarantineFileResult.Moved, outcome.Result);
            Assert.False(File.Exists(file));
            Assert.Equal(sha + ".bin", outcome.StoredAs);
            Assert.Equal("contenido del programa", File.ReadAllText(Path.Combine(dir, outcome.StoredAs!)));
            Assert.Single(Directory.GetFiles(dir));   // no temporary left over
        }

        [Fact]
        public void A_copy_already_stored_with_the_same_hash_counts()
        {
            var first = TempFiles.NewFile("a.exe", "mismo");
            var second = TempFiles.NewFile("b.exe", "mismo");
            var dir = TempFiles.NewDir("cuarentena");
            Assert.Equal(QuarantineFileResult.Moved, FileQuarantine.Move(first, ShaOf(first), dir).Result);
            Assert.Equal(QuarantineFileResult.Moved, FileQuarantine.Move(second, ShaOf(second), dir).Result);
            Assert.False(File.Exists(second));
            Assert.Single(Directory.GetFiles(dir));
        }

        [Fact]
        public void Refuses_a_file_that_changed()
        {
            var file = TempFiles.NewFile("virus.exe", "otro contenido");
            var dir = TempFiles.NewDir("cuarentena");
            var outcome = FileQuarantine.Move(file, new string('A', 64), dir);
            Assert.Equal(QuarantineFileResult.Changed, outcome.Result);
            Assert.Null(outcome.StoredAs);
            Assert.True(File.Exists(file));
            Assert.Empty(Directory.GetFiles(dir));
        }

        [Fact]
        public void Refuses_a_missing_file()
        {
            var dir = TempFiles.NewDir("cuarentena");
            Assert.Equal(QuarantineFileResult.Missing, FileQuarantine.Move(TempFiles.NewPath("nada.exe"), new string('A', 64), dir).Result);
        }

        [Fact]
        public void Refuses_a_junction_or_symlink()
        {
            var real = TempFiles.NewDir("real");
            var inside = Path.Combine(real, "virus.exe");
            File.WriteAllText(inside, "x");
            var link = Path.Combine(TempFiles.NewDir("enlaces"), "enlace");
            Junction.Create(link, real);
            var dir = TempFiles.NewDir("cuarentena");
            // The junction itself, and a file reached through it: neither is followed.
            Assert.Equal(QuarantineFileResult.NotARegularFile, FileQuarantine.Move(link, ShaOf(inside), dir).Result);
            Assert.Equal(QuarantineFileResult.NotARegularFile, FileQuarantine.Move(Path.Combine(link, "virus.exe"), ShaOf(inside), dir).Result);
            Assert.True(File.Exists(inside));
            Assert.Empty(Directory.GetFiles(dir));
        }

        [Theory] // the hash becomes a file name: only 64 hex characters get that far
        [InlineData("")]
        [InlineData("ABC")]
        [InlineData(@"..\..\evil")]
        [InlineData("GGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGG")]
        public void Refuses_a_hash_that_is_not_64_hex_characters(string hash)
        {
            var file = TempFiles.NewFile("virus.exe");
            var dir = TempFiles.NewDir("cuarentena");
            Assert.Equal(QuarantineFileResult.Failed, FileQuarantine.Move(file, hash, dir).Result);
            Assert.True(File.Exists(file));
            Assert.Empty(Directory.GetFiles(dir));
        }

        [Fact] // it never creates the folder: the service does, protected
        public void Refuses_a_quarantine_folder_that_does_not_exist()
        {
            var file = TempFiles.NewFile("virus.exe");
            var missing = Path.Combine(TempFiles.NewDir("x"), "cuarentena");
            Assert.Equal(QuarantineFileResult.Failed, FileQuarantine.Move(file, ShaOf(file), missing).Result);
            Assert.False(Directory.Exists(missing));
            Assert.True(File.Exists(file));
        }

        [Fact] // FABX writes there as SYSTEM: a link would send the copy anywhere
        public void Refuses_a_quarantine_folder_that_is_a_junction()
        {
            var file = TempFiles.NewFile("virus.exe");
            var elsewhere = TempFiles.NewDir("otro-sitio");
            var link = Path.Combine(TempFiles.NewDir("enlaces"), "cuarentena");
            Junction.Create(link, elsewhere);
            Assert.Equal(QuarantineFileResult.Failed, FileQuarantine.Move(file, ShaOf(file), link).Result);
            Assert.Empty(Directory.GetFiles(elsewhere));
            Assert.True(File.Exists(file));
        }

        [Fact] // the copy FABX made is removed when the original cannot be deleted: no duplicate is left behind
        public void Removes_its_own_copy_when_the_original_cannot_be_deleted()
        {
            var folder = TempFiles.NewDir("programa");
            var exe = Path.Combine(folder, "FABX.TestHelper.exe");
            File.Copy(TestHelper.Path, exe);
            var dir = TempFiles.NewDir("cuarentena");
            var psi = new System.Diagnostics.ProcessStartInfo(exe, "wait") { UseShellExecute = false, CreateNoWindow = true };
            using var running = System.Diagnostics.Process.Start(psi)!;   // its image is mapped: it cannot be deleted
            try
            {
                System.Threading.Thread.Sleep(300);
                // Preconditions: the open Move does succeeds on the running exe, and only deleting it is refused.
                using (var probe = Fabx.Core.Native.NativeMethods.CreateFile(exe, Fabx.Core.Native.NativeMethods.DELETE | Fabx.Core.Native.NativeMethods.GENERIC_READ,
                    Fabx.Core.Native.NativeMethods.FILE_SHARE_READ, IntPtr.Zero, Fabx.Core.Native.NativeMethods.OPEN_EXISTING,
                    Fabx.Core.Native.NativeMethods.FILE_FLAG_OPEN_REPARSE_POINT | Fabx.Core.Native.NativeMethods.FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero))
                    Assert.False(probe.IsInvalid, "the open succeeds: the failure must come from the delete");
                Assert.Throws<UnauthorizedAccessException>(() => File.Delete(exe));
                var result = FileQuarantine.Move(exe, ShaOf(exe), dir);
                Assert.Equal(QuarantineFileResult.Failed, result.Result);
                Assert.Null(result.StoredAs);
                Assert.True(File.Exists(exe));
                Assert.Empty(Directory.GetFiles(dir));
            }
            finally { running.Kill(); running.WaitForExit(); }
        }

        [Fact] // the read-only attribute does not let a file dodge the move, and no attribute of the original is changed first
        public void Moves_a_read_only_file()
        {
            var file = TempFiles.NewFile("virus.exe", "solo lectura");
            File.SetAttributes(file, FileAttributes.ReadOnly);
            var dir = TempFiles.NewDir("cuarentena");
            var outcome = FileQuarantine.Move(file, ShaOf(file), dir);
            Assert.Equal(QuarantineFileResult.Moved, outcome.Result);
            Assert.False(File.Exists(file));
            Assert.Equal("solo lectura", File.ReadAllText(Path.Combine(dir, outcome.StoredAs!)));
        }

        [Fact]
        public void Refuses_a_folder()
        {
            var folder = TempFiles.NewDir("carpeta");
            Assert.Equal(QuarantineFileResult.NotARegularFile, FileQuarantine.Move(folder, new string('A', 64), TempFiles.NewDir("cuarentena")).Result);
        }

        [Fact] // never opens a Windows file, not even to read it: the path alone decides
        public void Refuses_a_file_outside_user_folders()
        {
            var dir = TempFiles.NewDir("cuarentena");
            var notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\notepad.exe");
            var outcome = FileQuarantine.Move(notepad, new string('A', 64), dir);
            Assert.Equal(QuarantineFileResult.NotUserWritable, outcome.Result);
            Assert.Null(outcome.StoredAs);
            Assert.Empty(Directory.GetFiles(dir));
        }

        [Fact]
        public void A_hard_link_loses_only_its_name()
        {
            var file = TempFiles.NewFile("virus.exe", "contenido");
            var other = Path.Combine(Path.GetDirectoryName(file)!, "otro-nombre.exe");
            Assert.True(CreateHardLink(other, file, IntPtr.Zero), "CreateHardLink: " + Marshal.GetLastWin32Error());
            var aclBefore = new FileInfo(other).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access);
            var dir = TempFiles.NewDir("cuarentena");

            Assert.Equal(QuarantineFileResult.Moved, FileQuarantine.Move(file, ShaOf(file), dir).Result);

            Assert.False(File.Exists(file));
            Assert.Equal("contenido", File.ReadAllText(other));
            Assert.Equal(aclBefore, new FileInfo(other).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access));
            Assert.Single(Directory.GetFiles(dir));
        }
    }
}
