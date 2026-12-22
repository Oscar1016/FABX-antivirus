using System;
using System.Collections.Generic;
using Fabx.Installer.Actions;
using Xunit;

namespace Fabx.Installer.Tests
{
    public class UninstallDecisionTests
    {
        public static IEnumerable<object[]> Table() => new[]
        {
            // property, uiLevel, known, pending, quarantine, expected prompt, expected choice
            new object[] { "", 5, true, 2, 0, Prompt.AskPending, Choice.Close },
            new object[] { "", 3, true, 2, 4, Prompt.AskPending, Choice.Close },             // Settings: basic UI
            new object[] { "", 2, true, 2, 4, Prompt.None, Choice.Close },                   // silent: closes, never leaves anything frozen
            new object[] { "", 5, true, 0, 0, Prompt.None, Choice.Close },
            new object[] { "", 5, true, 0, 3, Prompt.InformQuarantine, Choice.Close },
            new object[] { "", 2, true, 0, 3, Prompt.None, Choice.Close },
            new object[] { "", 5, false, 0, 0, Prompt.None, Choice.Close },                  // cannot know: no question
            new object[] { "", 5, false, 0, 3, Prompt.InformQuarantine, Choice.Close },
            new object[] { "close", 5, true, 2, 3, Prompt.None, Choice.Close },              // the property wins
            new object[] { "RESUME", 5, true, 2, 3, Prompt.None, Choice.Resume },
            new object[] { " Resume ", 2, true, 2, 0, Prompt.None, Choice.Resume },
            new object[] { "resume", 5, false, 0, 0, Prompt.None, Choice.Resume },
            new object[] { "maybe", 5, true, 2, 0, Prompt.AskPending, Choice.Close },       // invalid = not given
            new object[] { "1", 2, true, 2, 0, Prompt.None, Choice.Close },
            new object[] { null!, 5, true, 1, 0, Prompt.AskPending, Choice.Close },
        };

        [Theory]
        [MemberData(nameof(Table))]
        public void Decide(string? property, int uiLevel, bool known, int pending, int quarantine, Prompt prompt, Choice choice)
        {
            var d = UninstallDecision.Decide(property, uiLevel, known, pending, quarantine);
            Assert.Equal(prompt, d.Prompt);
            Assert.Equal(choice, d.Choice);
        }

        [Theory]
        [InlineData(UiAnswer.Yes, Choice.Close)]
        [InlineData(UiAnswer.No, Choice.Resume)]
        [InlineData(UiAnswer.Other, Choice.Close)]
        public void Answer(UiAnswer answer, Choice expected) => Assert.Equal(expected, UninstallDecision.FromAnswer(answer));
    }

    public class PendingListTests
    {
        [Fact]
        public void EmptyArray_IsKnownAndEmpty()
        {
            Assert.True(PendingList.TryParse("[]\r\n", out var names));
            Assert.Empty(names);
        }

        [Fact]
        public void Names_AreRead_AndOtherMembersIgnored()
        {
            var json = "[{\"pid\":12,\"startTimeUtc\":\"2026-01-01T00:00:00.0000000Z\",\"imagePath\":\"C:\\\\x\\\\a.exe\",\"name\":\"a.exe\",\"kind\":\"Stealer\"},{\"pid\":3,\"name\":\"b.exe\"}]";
            Assert.True(PendingList.TryParse(json, out var names));
            Assert.Equal(new[] { "a.exe", "b.exe" }, names);
        }

        [Fact]
        public void NonAscii_EscapedAsUnicode_IsDecoded()
        {
            Assert.True(PendingList.TryParse("[{\"name\":\"ni\\u00f1o-\\u4e2d.exe\"}]", out var names));
            Assert.Equal("niño-中.exe", Assert.Single(names));
        }

        [Fact]
        public void BracesAndBracketsInNames_SurviveAsText()
        {
            Assert.True(PendingList.TryParse("[{\"name\":\"{0}[1]@COUNT@.exe\"}]", out var names));
            Assert.Equal("{0}[1]@COUNT@.exe", Assert.Single(names));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("garbage")]
        [InlineData("[")]
        [InlineData("{}")]
        [InlineData("null")]
        [InlineData("[1,2]")]
        [InlineData("[null]")]
        [InlineData("Se ha dejado: nada")]
        public void Garbage_IsCannotKnow(string? text)
        {
            Assert.False(PendingList.TryParse(text, out var names));
            Assert.Empty(names);
        }
    }

    public class UninstallTextsTests
    {
        private static UninstallTexts Es() => new()
        {
            QuestionOne = "Hay 1 programa congelado por FABX: @NAMES@. ¿Cerrarlo?",
            QuestionMany = "Hay @COUNT@ programas congelados por FABX: @NAMES@. ¿Cerrarlos?",
            More = "…y @MORE@ más",
            QuarantineOne = "También se borrará el archivo que FABX apartó en cuarentena.",
            QuarantineMany = "También se borrarán los @FILES@ archivos que FABX apartó en cuarentena.",
            LeftOver = "No se pudo quitar todo: @DETAILS@",
            LeftKept = "Se conserva: @DETAILS@",
            LeftDamaged = "Dañado: @DETAILS@",
        };

        private static string[] Names(int n)
        {
            var list = new string[n];
            for (var i = 0; i < n; i++) list[i] = $"p{i + 1}.exe";
            return list;
        }

        [Fact]
        public void OneProgram_UsesTheSingularText_NoQuarantineLine()
        {
            var text = Es().Question(Names(1), 0);
            Assert.Equal("Hay 1 programa congelado por FABX: p1.exe. ¿Cerrarlo?", text);
        }

        [Fact]
        public void ExactlyTenNames_NoMoreSuffix()
        {
            var text = Es().Question(Names(10), 0);
            Assert.Contains("p10.exe", text);
            Assert.DoesNotContain("más", text);
            Assert.StartsWith("Hay 10 programas congelados por FABX: p1.exe, p2.exe", text);
        }

        [Fact]
        public void MoreThanTen_ShowsTenAndTheRest()
        {
            var text = Es().Question(Names(13), 0);
            Assert.Contains("p10.exe, …y 3 más", text);
            Assert.DoesNotContain("p11.exe", text);
            Assert.StartsWith("Hay 13 programas", text);
        }

        [Fact]
        public void QuarantineLine_OnlyWhenThereAreFiles()
        {
            Assert.DoesNotContain("cuarentena", Es().Question(Names(2), 0));
            Assert.EndsWith("También se borrarán los 7 archivos que FABX apartó en cuarentena.", Es().Question(Names(2), 7));
            Assert.EndsWith("También se borrará el archivo que FABX apartó en cuarentena.", Es().Question(Names(2), 1));
            Assert.Equal("", Es().QuarantineLine(0));
        }

        [Fact]
        public void TextsComeFromTheParameters_SoEnglishWorksToo()
        {
            var en = new UninstallTexts
            {
                QuestionMany = "FABX froze @COUNT@ programs: @NAMES@. Close them?",
                QuestionOne = "x",
                More = "...and @MORE@ more",
                QuarantineMany = "@FILES@ files will be deleted.",
                QuarantineOne = "one file",
                LeftOver = "Left: @DETAILS@",
            };
            Assert.Equal("FABX froze 12 programs: p1.exe, p2.exe, p3.exe, p4.exe, p5.exe, p6.exe, p7.exe, p8.exe, p9.exe, p10.exe, ...and 2 more. Close them?\n\n3 files will be deleted.",
                en.Question(Names(12), 3));
            Assert.Equal("Left: a", en.Left("a"));
        }

        [Fact]
        public void BracesAndPlaceholdersInNames_DoNotBreakOrGetReplaced()
        {
            var names = new[] { "{0}.exe", "a{b.exe", "@COUNT@.exe", "[1].exe", "100%.exe" };
            var text = Es().Question(names, 2);
            Assert.Contains("{0}.exe, a{b.exe, @COUNT@.exe, [1].exe, 100%.exe", text);
            Assert.StartsWith("Hay 5 programas", text);
        }

        [Fact]
        public void LeftText_IsChosenFromTheStateFolderOutcome()
        {
            var es = Es();
            Assert.Equal("Se conserva: a", es.Left("a", StateFolderOutcome.Kept));
            Assert.Equal("Dañado: a", es.Left("a", StateFolderOutcome.Damaged));
            Assert.Equal("No se pudo quitar todo: a", es.Left("a", StateFolderOutcome.Deleted));
            Assert.Equal("No se pudo quitar todo: a", es.Left("a", StateFolderOutcome.Unknown));
        }

        [Fact]
        public void LeftDetails_WithBraces_AreKept() => Assert.Equal("No se pudo quitar todo: {0} @NAMES@", Es().Left("{0} @NAMES@"));
    }
}
