using System;
using System.IO;
using Fabx.Core.Identity;
using Xunit;

namespace Fabx.Core.Tests
{
    public class FileSignatureTests
    {
        [Fact]
        public void Catalog_signed_system_binary_is_valid_microsoft()
        {
            var s = FileSignature.Check(Environment.ExpandEnvironmentVariables(@"%WINDIR%\System32\cmd.exe"));
            Assert.Equal(SignatureState.Valid, s.State);
            Assert.Equal("Microsoft Windows", s.Signer);
        }

        [Fact]
        public void Embedded_signed_binary_is_valid_with_signer()
        {
            var s = FileSignature.Check(Environment.ExpandEnvironmentVariables(@"%ProgramFiles%\dotnet\dotnet.exe"));
            Assert.Equal(SignatureState.Valid, s.State);
            Assert.False(string.IsNullOrEmpty(s.Signer)); // dotnet.exe is signed by ".NET"; the exact name varies by release
        }

        [Fact]
        public void Own_unsigned_build_is_unsigned()
        {
            Assert.Equal(SignatureState.Unsigned, FileSignature.Check(TestHelper.Path).State);
        }

        [Fact]
        public void Tampered_signed_file_is_invalid()
        {
            var copy = TempFiles.NewPath("tampered.exe");
            File.Copy(Environment.ExpandEnvironmentVariables(@"%ProgramFiles%\dotnet\dotnet.exe"), copy);
            var bytes = File.ReadAllBytes(copy);
            bytes[0x400] ^= 0xFF;
            File.WriteAllBytes(copy, bytes);
            Assert.Equal(SignatureState.Invalid, FileSignature.Check(copy).State);
        }

        [Fact]
        public void Missing_file_is_unsigned()
        {
            Assert.Equal(SignatureState.Unsigned, FileSignature.Check(@"C:\no\existe.exe").State);
        }
    }
}
