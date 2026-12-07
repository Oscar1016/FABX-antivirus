using System;
using System.IO;
using System.Linq;
using Fabx.Core.Config;
using Xunit;

namespace Fabx.Core.Tests
{
    public class PathPatternTests
    {
        [Fact] // Review Focus 5
        public void Expands_tokens_for_a_profile_with_spanish_name()
        {
            var p = Profiles.NewProfile("José Núñez");
            var r = PathPattern.Expand(@"{AppData}\Exodus\seed.seco", p).Single();
            Assert.Equal(Path.Combine(p.ProfileDir, @"AppData\Roaming\Exodus\seed.seco"), r);
            Assert.Equal(Path.Combine(p.ProfileDir, @"AppData\Local\x"), PathPattern.Expand(@"{LocalAppData}\x", p).Single());
            Assert.Equal(Path.Combine(p.ProfileDir, "y"), PathPattern.Expand(@"{UserProfile}\y", p).Single());
        }

        [Fact]
        public void Star_segment_matches_existing_subfolders_only()
        {
            var profile = Profiles.NewProfile("ana",
                @"AppData\Local\Google\Chrome\User Data\Default\Login Data",
                @"AppData\Local\Google\Chrome\User Data\Profile 1\Login Data",
                @"AppData\Local\Google\Chrome\User Data\Local State");   // a file: not a profile folder
            var r = PathPattern.Expand(@"{LocalAppData}\Google\Chrome\User Data\*\Login Data", profile);
            Assert.Equal(2, r.Count);
            Assert.All(r, x => Assert.EndsWith(@"\Login Data", x));
        }

        [Fact]
        public void Star_in_file_name_matches_files()
        {
            var profile = Profiles.NewProfile("ana", @"AppData\Roaming\discord\Local Storage\leveldb\000003.ldb", @"AppData\Roaming\discord\Local Storage\leveldb\LOG");
            var r = PathPattern.Expand(@"{AppData}\discord\Local Storage\leveldb\*.ldb", profile);
            Assert.EndsWith(@"\000003.ldb", Assert.Single(r));
        }

        [Fact]
        public void Star_under_a_missing_folder_gives_nothing()
        {
            var profile = Profiles.NewProfile("ana");
            Assert.Empty(PathPattern.Expand(@"{LocalAppData}\Nope\*\Login Data", profile));
        }

        [Fact]
        public void Desktop_includes_onedrive_desktop_when_present()
        {
            var profile = Profiles.NewProfile("ana", @"OneDrive\Desktop\keep.txt");
            var r = PathPattern.Expand(@"{Desktop}\contraseñas.txt", profile);
            Assert.Equal(2, r.Count);
            Assert.Contains(Path.Combine(profile.ProfileDir, @"OneDrive\Desktop\contraseñas.txt"), r);
            Assert.Single(PathPattern.Expand(@"{Desktop}\contraseñas.txt", Profiles.NewProfile("sin onedrive")));
        }

        [Fact] // Review Focus 5
        public void Several_profiles_expand_independently()
        {
            var a = Profiles.NewProfile("ana"); var b = Profiles.NewProfile("José Núñez");
            var r = PathPattern.ExpandForAll(@"{AppData}\Electrum\wallets\default_wallet", new[] { a, b });
            Assert.Equal(2, r.Count);
        }

        [Fact] // pre-flight ruling: an absolute path is the same file for every profile
        public void Absolute_pattern_is_returned_once_for_all_profiles()
        {
            var a = Profiles.NewProfile("ana"); var b = Profiles.NewProfile("bea");
            Assert.Equal(new[] { @"C:\cebos\wallet.dat" }, PathPattern.ExpandForAll(@"C:\cebos\wallet.dat", new[] { a, b }));
        }

        [Fact]
        public void Bad_patterns_never_throw()
        {
            var p = Profiles.NewProfile("ana");
            foreach (var bad in new[] { "", "bad\0path", @"{AppData}\a|b\*", @"{Nope}\x", @"\?\GLOBALROOT\x\*" })
                Assert.NotNull(PathPattern.Expand(bad, p));
            Assert.Empty(PathPattern.Expand(@"{Nope}\x", p));
            Assert.Single(PathPattern.Expand(@"{AppData}\{3F2504E0-4F89-11D3-9A0C-0305E82C3301}\x", p));   // GUID folder names are not tokens
        }

        [Fact]
        public void Program_files_tokens_expand_to_the_machine_folders()
        {
            var p = Profiles.NewProfile("ana");
            Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Steam\config"),
                PathPattern.Expand(@"{ProgramFilesX86}\Steam\config", p).Single());
            Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"App\x.exe"),
                PathPattern.Expand(@"{ProgramFiles}\App\x.exe", p).Single());
        }

        [Fact]
        public void Real_profiles_include_the_current_user()
        {
            Assert.Contains(UserProfiles.Enumerate(), p => string.Equals(p.ProfileDir, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.OrdinalIgnoreCase));
        }
    }

    public static class Profiles
    {
        /// <summary>A fake profile folder Users\&lt;name&gt; under the test run's temp folder, with these files in it.</summary>
        public static UserProfile NewProfile(string name, params string[] files)
        {
            var dir = TempFiles.NewDir(Path.Combine("Users", name));
            foreach (var f in files)
            {
                var full = Path.Combine(dir, f);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, "fake");
            }
            return new UserProfile("S-1-5-21-0-0-0-1001", dir);
        }
    }
}
