using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Fabx.Core.Engine;
using Fabx.Core.Ipc;
using Fabx.Core.State;
using Fabx.Core.Identity;
using Xunit;

namespace Fabx.Ui.Tests
{
    public class ConfirmFlowTests
    {
        private static readonly Texts Es = Texts.For(new CultureInfo("es"));

        private sealed class Harness
        {
            public EngineStatus Status { get; } = new();
            public List<PipeRequest> Sent { get; } = new();
            public List<ConfirmView> Asked { get; } = new();
            public List<string> Messages { get; } = new();
            public bool Answer { get; set; }
            public PipeResponse? OpAnswer { get; set; }
            public Exception? Throw { get; set; }
            public PipeResponse? StatusAnswer { get; set; }

            public int Run(params string[] args)
            {
                var flow = new ConfirmFlow(
                    request =>
                    {
                        Sent.Add(request);
                        if (Throw != null) throw Throw;
                        if (request.Op == Ops.Status) return StatusAnswer ?? new PipeResponse { Ok = true, Status = Status };
                        return OpAnswer ?? new PipeResponse { Ok = true };
                    },
                    view => { Asked.Add(view); return Answer; },
                    Messages.Add,
                    Es);
                return flow.Run(args);
            }

            public IEnumerable<PipeRequest> Decisions => Sent.Where(r => r.Op != Ops.Status);
        }

        private static FrozenGroupView Group(string id = "g1") => new()
        {
            Group = id,
            Kind = FreezeKind.Decoy,
            Culprit = new MemberView { Pid = 4242, ImagePath = @"C:\Users\ana\Downloads\Hack Launcher.exe", Sha256 = "ABCD", Signer = null, SignatureState = SignatureState.Unsigned },
        };

        [Fact]
        public void Nothing_is_sent_without_the_users_yes()
        {
            var h = new Harness { Answer = false };
            h.Status.Frozen.Add(Group());

            Assert.Equal(1, h.Run("release", "g1"));

            Assert.Single(h.Asked);
            Assert.Empty(h.Decisions);
            Assert.All(h.Sent, r => Assert.Equal(Ops.Status, r.Op));
        }

        [Fact]
        public void Yes_sends_the_one_matching_request()
        {
            var h = new Harness { Answer = true };
            h.Status.Frozen.Add(Group("g1"));
            h.Status.Frozen.Add(Group("g2"));

            Assert.Equal(0, h.Run("release", "g2"));
            var release = Assert.Single(h.Decisions);
            Assert.Equal(Ops.ReleaseGroup, release.Op);
            Assert.Equal("g2", release.Id);

            Assert.Empty(h.Messages);
        }

        [Fact]
        public void Giving_the_internet_back_is_asked_too_and_names_the_program()
        {
            const string path = @"C:\Users\ana\Downloads\Hack Launcher.exe";
            var no = new Harness { Answer = false };
            no.Status.Blocked.Add(new BlockedProgramView { ImagePath = path, Sha256 = "ABCD" });
            Assert.Equal(1, no.Run("network", path));
            Assert.Empty(no.Decisions);
            var asked = Assert.Single(no.Asked);
            Assert.Equal("¿Devolver internet a este programa?", asked.Title);
            Assert.Equal(new[] { "Programa: Hack Launcher.exe", "Ruta: " + path, "SHA-256: ABCD" }, asked.Facts(Es).Select(f => f[0].Text + ": " + f[1].Text));   // nothing is said of a signature nobody knows

            var yes = new Harness { Answer = true };
            yes.Status.Blocked.Add(new BlockedProgramView { ImagePath = path, Sha256 = "ABCD" });
            Assert.Equal(0, yes.Run("network", path));
            var sent = Assert.Single(yes.Decisions);
            Assert.Equal((Ops.ReturnNetwork, path), (sent.Op, sent.Id));

            var gone = new Harness { Answer = true };
            Assert.Equal(3, gone.Run("network", path));
            Assert.Empty(gone.Decisions);
        }

        [Fact]
        public void Status_is_asked_for_every_session()
        {
            var h = new Harness { Answer = false };
            h.Status.Frozen.Add(Group());
            h.Run("release", "g1");
            var status = Assert.Single(h.Sent);
            Assert.Equal(Ops.Status, status.Op);
            Assert.Equal(-1, status.AfterVersion);
        }

        [Fact]
        public void Confirm_view_names_the_program_and_its_path()
        {
            var h = new Harness { Answer = false };
            h.Status.Frozen.Add(Group());

            h.Run("release", "g1");
            var release = h.Asked.Single();
            Assert.Equal("Hack Launcher.exe", release.ProgramName);
            Assert.Equal(@"C:\Users\ana\Downloads\Hack Launcher.exe", release.ImagePath);
            Assert.Equal("ABCD", release.Sha256);

        }

        [Theory]
        [InlineData()]
        [InlineData("release")]
        [InlineData("release", "g1", "g2")]
        [InlineData("release", "g1", "--folder")]
        [InlineData("release", "")]
        [InlineData("release", "g\"1")]
        [InlineData("release", "g\n1")]
        [InlineData("allow-network")]
        [InlineData("allow-network", "n1", "--all")]
        [InlineData("allow-network", "n1", "--folder", "x")]
        [InlineData("allow-network", "--folder", "n1")]
        [InlineData("allow-network", "n1", "--yes")]
        [InlineData("--yes", "release", "g1")]
        [InlineData("approve", "g1")]
        [InlineData("RELEASE", "g1")]
        public void Unknown_arguments_do_nothing(params string[] args)
        {
            var h = new Harness { Answer = true };
            h.Status.Frozen.Add(Group());

            Assert.Equal(2, h.Run(args));
            Assert.Empty(h.Sent);
            Assert.Empty(h.Asked);
            Assert.Single(h.Messages);
        }

        [Fact]
        public void Missing_item_exits_3()
        {
            var h = new Harness { Answer = true };
            h.Status.Frozen.Add(Group("g1"));

            Assert.Equal(3, h.Run("release", "gone"));
            Assert.Equal(3, h.Run("release", "n1"));
            Assert.Empty(h.Asked);
            Assert.Empty(h.Decisions);
            Assert.All(h.Messages, m => Assert.Equal(Es.ApproveNotPending, m));
            Assert.Equal(2, h.Messages.Count);
        }

        [Fact]
        public void The_service_refusing_gives_exit_2_with_its_reason()
        {
            var h = new Harness { Answer = true, OpAnswer = PipeResponse.Fail("no encontrado") };
            h.Status.Frozen.Add(Group());

            Assert.Equal(2, h.Run("release", "g1"));
            Assert.Equal(Es.ApproveFailed("no encontrado"), Assert.Single(h.Messages));
            Assert.Contains("no encontrado", h.Messages[0]);
        }

        [Theory]
        [InlineData(typeof(TimeoutException))]
        [InlineData(typeof(IOException))]
        [InlineData(typeof(UntrustedServerException))]
        public void A_transport_error_gives_exit_2_and_a_message(Type error)
        {
            var h = new Harness { Answer = true, Throw = (Exception)Activator.CreateInstance(error, "boom")! };
            h.Status.Frozen.Add(Group());

            Assert.Equal(2, h.Run("release", "g1"));
            Assert.Empty(h.Asked);   // status failed: nothing to confirm
            Assert.Equal(Es.ApproveFailed("boom"), Assert.Single(h.Messages));
        }

        [Fact]
        public void A_refused_status_gives_exit_2()
        {
            var h = new Harness { Answer = true, StatusAnswer = PipeResponse.Fail("nivel insuficiente") };
            Assert.Equal(2, h.Run("release", "g1"));
            Assert.Empty(h.Asked);
            Assert.Single(h.Sent);
            Assert.Contains("nivel insuficiente", Assert.Single(h.Messages));
        }

        [Fact]
        public void The_request_carries_the_path_that_was_shown()
        {
            var h = new Harness { Answer = true };
            var path = @"C:\Users\ana\Downloads\" + "\u202Eexe.emorhc";
            var group = Group();
            group.Culprit.ImagePath = path;
            h.Status.Frozen.Add(group);

            Assert.Equal(0, h.Run("release", "g1"));
            Assert.Equal(path, Assert.Single(h.Decisions).ExpectedPath);          // the real path, not the marked one
            Assert.Equal(@"C:\Users\ana\Downloads\[U+202E]exe.emorhc", h.Asked.Single().ImagePath);
        }

        [Fact]
        public void A_release_request_carries_the_subject_path_the_confirmation_showed()
        {
            var h = new Harness { Answer = true };
            h.Status.Frozen.Add(Group());
            h.Run("release", "g1");
            Assert.Equal(@"C:\Users\ana\Downloads\Hack Launcher.exe", Assert.Single(h.Decisions).ExpectedPath);

            // A browser driven through debugging: what is shown, and so sent, is the launcher.
            h.Sent.Clear();
            var browser = Group("g2");
            browser.Kind = FreezeKind.BrowserDebug;
            browser.Culprit = new MemberView { ImagePath = @"C:\Program Files\Chrome\chrome.exe", SignatureState = SignatureState.Valid, Signer = "Google LLC" };
            browser.Launcher = new MemberView { ImagePath = @"C:\Users\ana\Downloads\Launcher.exe", SignatureState = SignatureState.Unsigned };
            h.Status.Frozen.Add(browser);
            h.Run("release", "g2");
            Assert.Equal(@"C:\Users\ana\Downloads\Launcher.exe", Assert.Single(h.Decisions).ExpectedPath);
            Assert.Equal(@"C:\Users\ana\Downloads\Launcher.exe", h.Asked.Last().ImagePath);
        }

        [Fact]
        public void A_group_whose_subject_is_gone_is_never_released()
        {
            var h = new Harness { Answer = true };
            var group = Group();
            group.SubjectMissing = true;
            h.Status.Frozen.Add(group);
            Assert.Equal(2, h.Run("release", "g1"));
            Assert.Empty(h.Asked);
            Assert.Empty(h.Decisions);
            Assert.Equal(Es.ApproveSubjectGone, Assert.Single(h.Messages));

            // A subject without a path cannot be named to the service either.
            h.Messages.Clear();
            var nameless = Group("g2");
            nameless.Culprit.ImagePath = "";
            h.Status.Frozen.Add(nameless);
            Assert.Equal(2, h.Run("release", "g2"));
            Assert.Empty(h.Asked);
            Assert.Equal(Es.ApproveSubjectGone, Assert.Single(h.Messages));
        }

        [Fact]
        public void The_item_having_changed_gives_exit_2_and_the_changed_message()
        {
            var h = new Harness { Answer = true, OpAnswer = PipeResponse.Fail(Ops.ChangedError) };
            h.Status.Frozen.Add(Group());
            Assert.Equal(2, h.Run("release", "g1"));
            Assert.Equal(Es.ApproveChanged, Assert.Single(h.Messages));
        }

        [Fact]
        public void Path_keyed_ids_with_inner_backslashes_are_found_and_sent()
        {
            var id = @"C:\USERS\ANA\APPDATA\LOCAL\FOO\TOOL.EXE";
            var h = new Harness { Answer = true };
            h.Status.Frozen.Add(Group(id));
            Assert.Equal(0, h.Run("release", id));
            Assert.Equal(id, Assert.Single(h.Decisions).Id);
            Assert.Equal(2, h.Run("release", id + "\\"));   // a trailing backslash would escape the closing quote
        }

        [Theory]
        [InlineData(typeof(TimeoutException))]
        [InlineData(typeof(IOException))]
        [InlineData(typeof(UntrustedServerException))]
        public void An_error_before_the_request_was_written_says_it_could_not_be_done(Type error)
        {
            var h = new Harness { Answer = true };
            h.Status.Frozen.Add(Group());
            var calls = 0;
            var messages = new List<string>();
            var flow = new ConfirmFlow(
                r => ++calls == 1 ? new PipeResponse { Ok = true, Status = h.Status } : throw (Exception)Activator.CreateInstance(error, "no conecta")!,
                _ => true, messages.Add, Es);
            Assert.Equal(2, flow.Run(new[] { "release", "g1" }));
            Assert.Equal(Es.ApproveFailed("no conecta"), Assert.Single(messages));
        }

        [Fact]
        public void A_transport_error_after_the_yes_says_it_may_have_been_done()
        {
            var h = new Harness { Answer = true };
            h.Status.Frozen.Add(Group());
            var calls = 0;
            var messages = new List<string>();
            var flow = new ConfirmFlow(
                r => ++calls == 1 ? new PipeResponse { Ok = true, Status = h.Status } : throw new AnswerLostException("sin respuesta", new TimeoutException()),
                _ => true, messages.Add, Es);
            Assert.Equal(2, flow.Run(new[] { "release", "g1" }));
            Assert.Equal(Es.ApproveMaybeDone("sin respuesta"), Assert.Single(messages));
            Assert.NotEqual(Es.ApproveFailed("sin respuesta"), messages[0]);
        }

        [Fact]
        public void Framing_errors_are_transport_errors_too()
        {
            var h = new Harness { Answer = true, Throw = new InvalidDataException("mensaje enorme") };
            h.Status.Frozen.Add(Group());
            Assert.Equal(2, h.Run("release", "g1"));
            Assert.Equal(Es.ApproveFailed("mensaje enorme"), Assert.Single(h.Messages));
        }

        [Fact]
        public void ApproveArguments_and_the_helper_accept_the_same_ids()
        {
            foreach (var id in new[] { "g1", "n 1", "a-b_c", "", "a\"b", "a\\b", "a\\", "a\nb" })
                Assert.Equal(TrayLogic.ApproveArguments(id) != null, TrayLogic.IsSafeId(id));
        }
    }
}
