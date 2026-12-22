using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Fabx.Core.Config;
using Xunit;

namespace Fabx.Core.Tests
{
    public class FuzzPathPatternTests
    {
        private const int PerSeed = 300;

        private static readonly string[] Tokens = { "{UserProfile}", "{AppData}", "{LocalAppData}", "{Desktop}" };

        private static UserProfile NewProfile() => Profiles.NewProfile("José Núñez $1 (ñ)",
            @"AppData\Roaming\discord\Local Storage\leveldb\000003.ldb", @"AppData\Roaming\discord\Local Storage\leveldb\LOG",
            @"AppData\Local\Google\Chrome\User Data\Default\Login Data", @"AppData\Local\Google\Chrome\User Data\Perfil Ñandú\Login Data",
            @"Desktop\contraseñas.txt", @"OneDrive\Desktop\año.txt");

        private static readonly string[] Plain =
        {
            "discord", "Local Storage", "leveldb", "000003.ldb", "Google", "Chrome", "User Data", "Default", "Perfil Ñandú", "Login Data",
            "contraseñas.txt", "año.txt", "*", "*.ldb", "*.*", "Login*", "*ñ*", "**", "a*b*c", ".", "", "Roaming", "Local", "AppData",
        };

        private static readonly string[] Hostile =
        {
            "..", "...", " ", "con", "nul", "a|b", "a<b>", "\"q\"", "?", "a:b", "C:", "bad\0name", "\t", "\r\n", "{", "}", "{Nope}", "{Desktop}",
            "{AppData}", "{ProgramFiles}", "{3F2504E0-4F89-11D3-9A0C-0305E82C3301}", "$0", "${x}", "(a+)+", "[z-a]", "\uD800", "\u202E", "fin.", "fin ",
            "GLOBALROOT", "~1",
        };

        private static string Segment(Random r, bool hostile)
        {
            if (hostile && r.Next(4) == 0) return r.Next(10) == 0 ? new string(r.Pick('a', '*', 'ñ'), r.Pick(260, 3000, 40000)) : r.Pick(Hostile);
            return r.Pick(Plain);
        }

        private static string Pattern(Random r, string first, bool hostile)
        {
            var text = new StringBuilder(first);
            for (var n = r.Next(0, 7); n > 0; n--) text.Append(r.Next(8) == 0 ? "/" : r.Next(15) == 0 ? @"\\" : @"\").Append(Segment(r, hostile));
            if (r.Next(8) == 0) text.Append(r.Pick(@"\", "/", @"\\"));
            return text.ToString();
        }

        [Fact]
        public void Random_patterns_never_throw()
        {
            var profile = NewProfile();
            Fuzz.ForEachSeed(new[] { 1, 2, 3, 4 }, (r, input) =>
            {
                for (var i = 0; i < PerSeed; i++)
                {
                    var first = r.Next(3) == 0
                        ? r.Pick("", "*", "C:", "relative", "{ProgramFiles}", "{ProgramFilesX86}", "{nope}", "{userPROFILE}", @"Q:\no\existe")
                        : r.Pick(Tokens);
                    var pattern = Pattern(r, first, hostile: true);
                    // A leading double separator would make Windows look for a server on the network: it stays out.
                    if (pattern.Replace('/', '\\').StartsWith(@"\\", StringComparison.Ordinal)) pattern = pattern.TrimStart('\\', '/');
                    input(pattern);
                    var paths = PathPattern.Expand(pattern, profile);
                    Assert.All(paths, p => Assert.False(string.IsNullOrEmpty(p)));
                    PathPattern.ExpandForAll(pattern, new[] { profile, profile });
                }
            });
        }

        /// <summary>A profile token, then ordinary names and wildcards: the shape every shipped pattern has.</summary>
        [Fact]
        public void A_profile_pattern_without_dot_dot_stays_inside_that_profile()
        {
            var profile = NewProfile();
            var other = Profiles.NewProfile("otro", @"AppData\Roaming\discord\Local Storage\leveldb\000003.ldb");
            var inside = Path.GetFullPath(profile.ProfileDir) + @"\";
            var found = 0;
            Fuzz.ForEachSeed(new[] { 11, 12, 13, 14 }, (r, input) =>
            {
                for (var i = 0; i < PerSeed; i++)
                {
                    var pattern = Pattern(r, r.Pick(Tokens) + @"\", hostile: false);
                    input(pattern);
                    foreach (var path in PathPattern.Expand(pattern, profile))
                    {
                        found++;
                        Assert.True((path + @"\").StartsWith(inside, StringComparison.OrdinalIgnoreCase), "outside the profile: " + path);
                        Assert.False(path.StartsWith(other.ProfileDir, StringComparison.OrdinalIgnoreCase));
                        Assert.Equal(Path.GetFullPath(path), path);
                    }
                }
            });
            Assert.True(found > 100);
        }

        [Fact]
        public void Expanding_ignores_the_case_of_the_pattern()
        {
            var profile = NewProfile();
            var found = 0;
            Fuzz.ForEachSeed(new[] { 21, 22, 23, 24 }, (r, input) =>
            {
                for (var i = 0; i < PerSeed; i++)
                {
                    var pattern = Pattern(r, r.Pick(Tokens) + @"\", hostile: false);
                    var mixed = new string(pattern.Select(c => r.Next(2) == 0 ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c)).ToArray());
                    input(pattern + " | " + mixed);
                    var expected = new HashSet<string>(PathPattern.Expand(pattern, profile), StringComparer.OrdinalIgnoreCase);
                    found += expected.Count;
                    Assert.True(expected.SetEquals(PathPattern.Expand(mixed, profile)), "different paths");
                }
            });
            Assert.True(found > 100);
        }
    }
}
