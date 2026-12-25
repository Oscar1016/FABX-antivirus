using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Fabx.Core.Analysis;
using Fabx.Core.Engine;
using Fabx.Core.State;
using Xunit;

namespace Fabx.Ui.Tests
{
    /// <summary>What the alarm tells about a frozen program.</summary>
    public class ThiefStoryTests
    {
        private static readonly Texts Es = Texts.For(new CultureInfo("es"));
        private static readonly Texts En = Texts.For(new CultureInfo("en"));

        private static FrozenGroupView Group(FreezeKind kind, string? label) => new()
        {
            Group = "g",
            Kind = kind,
            ResourceLabel = label,
            Reason = "motivo del motor",
            Culprit = new MemberView { ImagePath = @"C:\Users\ana\Downloads\chrome.exe" },
            Launcher = kind == FreezeKind.BrowserDebug ? new MemberView { ImagePath = @"C:\Users\ana\Downloads\Hack.exe" } : null,
        };

        private static Trait Trait(string id) => new() { Id = id, Es = "Sabe " + id + ".", En = "It can " + id + "." };
        private static ProgramReport Found(params string[] ids) => new(ReadOutcome.Read, ids.Select(Trait).ToList());

        [Fact]
        public void It_says_why_the_program_was_frozen()
        {
            Assert.Equal("Abrió un cebo: cartera Exodus. Es un archivo trampa de FABX que los programas normales no buscan. No había datos tuyos.", ThiefStory.Why(Group(FreezeKind.Decoy, "cartera Exodus"), Es));
            Assert.Equal("Abrió un archivo tuyo: cookies de Chrome. Solo debería abrirlo la aplicación a la que pertenece.", ThiefStory.Why(Group(FreezeKind.GuardedFile, "cookies de Chrome"), Es));
            Assert.StartsWith("It opened a file of yours: Chrome cookies.", ThiefStory.Why(Group(FreezeKind.GuardedFile, "cookies de Chrome"), En));
            Assert.StartsWith("Hack.exe abrió chrome.exe a escondidas", ThiefStory.Why(Group(FreezeKind.BrowserDebug, null), Es));
            Assert.Equal("Motivo del motor", ThiefStory.Why(Group(FreezeKind.Other, null), Es));
            Assert.Equal("Motivo del motor", ThiefStory.Why(Group(FreezeKind.Decoy, null), Es));   // an older service gives no label
            Assert.Contains("[U+202E]", ThiefStory.Why(Group(FreezeKind.Decoy, "a\u202Eb"), Es));
        }

        [Theory]
        [InlineData("contraseñas de Chrome", "Contraseñas guardadas.")]
        [InlineData("clave de contraseñas de Firefox", "La clave que protege")]
        [InlineData("clave de cifrado de Edge", "La clave que protege")]
        [InlineData("cookies de Brave", "Cookies del navegador.")]
        [InlineData("tarjetas y autocompletar de Chrome", "Tarjetas y datos")]
        [InlineData("cartera MetaMask de Chrome", "Una cartera de criptomonedas.")]
        [InlineData("sesión de Discord", "Una sesión iniciada.")]
        [InlineData("cuentas de Steam", "Los datos de tus cuentas de juegos.")]
        [InlineData("autorización de Steam Guard", "Los datos de tus cuentas de juegos.")]
        [InlineData("servidores guardados de FileZilla", "Contraseñas de servidores.")]
        [InlineData("contraseñas.txt del escritorio", "Contraseñas apuntadas")]
        public void It_says_what_the_thing_it_went_for_is_good_for(string label, string start)
        {
            Assert.StartsWith(start, ThiefStory.Wanted(Group(FreezeKind.Decoy, label), Es));
            Assert.NotEqual(ThiefStory.Wanted(Group(FreezeKind.Decoy, label), Es), ThiefStory.Wanted(Group(FreezeKind.Decoy, label), En));
        }

        [Fact]
        public void What_is_not_known_is_not_invented()
        {
            Assert.Equal("", ThiefStory.Wanted(Group(FreezeKind.Decoy, "algo que alguien escribió en su fabx.json"), Es));
            Assert.Equal("", ThiefStory.Wanted(Group(FreezeKind.Other, null), Es));
            Assert.Equal(new[] { Es.InsideNothing }, ThiefStory.Inside(Found(), Es));
            foreach (var (outcome, text) in new[]
            {
                (ReadOutcome.Missing, Es.InsideMissing), (ReadOutcome.NotReadable, Es.InsideNotReadable), (ReadOutcome.Changed, Es.InsideChanged), (ReadOutcome.UnknownScript, Es.InsideUnknownScript),
            })
                Assert.Equal(new[] { text }, ThiefStory.Inside(new ProgramReport(outcome, new Trait[0]), Es));
        }

        [Fact]
        public void What_is_in_the_file_is_told_in_the_language_with_what_hides_it_and_where_it_came_from()
        {
            var report = Found("leer contraseñas") with { Hidden = true, PaddingBytes = 700L * 1024 * 1024, FromSite = "cdn.discordapp.com" };
            Assert.Equal(new[] { "Sabe leer contraseñas.", Es.InsideHidden, "Lleva 700 MB de relleno, un truco para que los antivirus no lo miren.", "Se descargó de cdn.discordapp.com." }, ThiefStory.Inside(report, Es));
            Assert.Equal("It can leer contraseñas.", ThiefStory.Inside(report, En)[0]);
            Assert.Single(ThiefStory.Inside(Found("x") with { PaddingBytes = 1024 * 1024 }, Es));   // a little filling is ordinary
        }

        private static string ShippedList => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config", "rasgos.json");

        [Fact]
        public void The_shipped_list_is_whole_and_in_both_languages()
        {
            var json = File.ReadAllText(ShippedList);
            var traits = TraitList.Load(ShippedList).Traits;
            Assert.True(traits.Count >= 20);
            Assert.Equal(json.Split(new[] { "\"id\"" }, StringSplitOptions.None).Length - 1, traits.Count);   // none was left out for being incomplete
            Assert.Equal(traits.Count, traits.Select(t => t.Id).Distinct().Count());
            Assert.All(traits, t =>
            {
                Assert.True(t.Es != t.En && t.Es.EndsWith(".") && t.En.EndsWith("."), t.Id);
                Assert.True(t.Es.Length <= 90 && t.En.Length <= 90, t.Id + " does not fit in the alarm");
            });
        }

        [Fact] // the tests above use invented lists: the shipped one recognises what it says
        public void The_shipped_list_recognises_a_typical_thief_and_not_an_ordinary_program()
        {
            string Write(string text)
            {
                var path = Path.Combine(Path.GetTempPath(), "fabx-" + Guid.NewGuid().ToString("N") + ".txt");
                File.WriteAllText(path, text, Encoding.ASCII);
                return path;
            }
            var reader = new ProgramReader(TraitList.Load(ShippedList));
            var thief = Write("...\\Google\\Chrome\\User Data\\Default\\Login Data encrypted_key ... \\discord\\Local Storage\\leveldb ... https://discord.com/api/webhooks/ ... .ROBLOSECURITY");
            var ordinary = Write("Microsoft Visual C++ Runtime Library. This program cannot be run in DOS mode. kernel32.dll CreateFileW GetAsyncKeyState https://discord.com/invite/x Login");
            try
            {
                Assert.Equal(new[] { "browser-passwords", "discord", "roblox", "send-discord" }, reader.Read(thief, "", null).Traits.Select(t => t.Id));
                Assert.Empty(reader.Read(ordinary, "", null).Traits);
            }
            finally { File.Delete(thief); File.Delete(ordinary); }
        }

        [Fact] // the words are data in a file anybody can read: FABX's own programs do not carry them
        public void FABX_does_not_look_like_what_it_looks_for()
        {
            var reader = new ProgramReader(TraitList.Load(ShippedList));
            foreach (var program in new[] { "FABX.Core.dll", "FABX.Ui.dll", "FABX.Tray.exe" })
            {
                var report = reader.Read(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, program), "", null);
                Assert.Equal(ReadOutcome.Read, report.Outcome);
                Assert.True(report.Traits.Count == 0, program + ": " + string.Join(", ", report.Traits.Select(t => t.Id)));
                Assert.False(report.Hidden);
            }
        }
    }
}
