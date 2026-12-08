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
            var result = FileQuarantine.Move(file, sha, dir, out var storedAs);
            Assert.Equal(QuarantineFileResult.Moved, result);
            Assert.False(File.Exists(file));
            Assert.Equal(sha + ".bin", storedAs);
            Assert.Equal("contenido del programa", File.ReadAllText(Path.Combine(dir, storedAs!)));
            Assert.Single(Directory.GetFiles(dir));   // no temporary left over
        }

        [Fact]
        public void A_copy_already_stored_with_the_same_hash_counts()
        {
            var first = TempFiles.NewFile("a.exe", "mismo");
            var second = TempFiles.NewFile("b.exe", "mismo");
            var dir = TempFiles.NewDir("cuarentena");
            Assert.Equal(QuarantineFileResult.Moved, FileQuarantine.Move(first, ShaOf(first), dir, out _));
            Assert.Equal(QuarantineFileResult.Moved, FileQuarantine.Move(second, ShaOf(second), dir, out _));
            Assert.False(File.Exists(second));
            Assert.Single(Directory.GetFiles(dir));
        }

        [Fact]
        public void Refuses_a_file_that_changed()
        {
            var file = TempFiles.NewFile("virus.exe", "otro contenido");
            var dir = TempFiles.NewDir("cuarentena");
            var result = FileQuarantine.Move(file, new string('A', 64), dir, out var storedAs);
            Assert.Equal(QuarantineFileResult.Changed, result);
            Assert.Null(storedAs);
            Assert.True(File.Exists(file));
            Assert.Empty(Directory.GetFiles(dir));
        }

        [Fact]
        public void Refuses_a_missing_file()
        {
            var dir = TempFiles.NewDir("cuarentena");
            Assert.Equal(QuarantineFileResult.Missing, FileQuarantine.Move(TempFiles.NewPath("nada.exe"), new string('A', 64), dir, out _));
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
            Assert.Equal(QuarantineFileResult.NotARegularFile, FileQuarantine.Move(link, ShaOf(inside), dir, out _));
            Assert.Equal(QuarantineFileResult.NotARegularFile, FileQuarantine.Move(Path.Combine(link, "virus.exe"), ShaOf(inside), dir, out _));
            Assert.True(File.Exists(inside));
            Assert.Empty(Directory.GetFiles(dir));
        }

        [Fact]
        public void Refuses_a_folder()
        {
            var folder = TempFiles.NewDir("carpeta");
            Assert.Equal(QuarantineFileResult.NotARegularFile, FileQuarantine.Move(folder, new string('A', 64), TempFiles.NewDir("cuarentena"), out _));
        }

        [Fact] // never opens a Windows file, not even to read it: the path alone decides
        public void Refuses_a_file_outside_user_folders()
        {
            var dir = TempFiles.NewDir("cuarentena");
            var notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\notepad.exe");
            Assert.Equal(QuarantineFileResult.NotUserWritable, FileQuarantine.Move(notepad, new string('A', 64), dir, out var storedAs));
            Assert.Null(storedAs);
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

            Assert.Equal(QuarantineFileResult.Moved, FileQuarantine.Move(file, ShaOf(file), dir, out _));

            Assert.False(File.Exists(file));
            Assert.Equal("contenido", File.ReadAllText(other));
            Assert.Equal(aclBefore, new FileInfo(other).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access));
            Assert.Single(Directory.GetFiles(dir));
        }
    }
}
