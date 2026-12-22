using System.IO;
using System.Linq;
using System.Text;
using Fabx.Core.Engine;
using Fabx.Core.Identity;
using Fabx.Core.State;
using Xunit;

namespace Fabx.Core.Tests
{
    /// <summary>The signature state is an enum in code and stays the same text in saved files and on the pipe.</summary>
    public class SignatureStateTextTests
    {
        [Fact]
        public void A_state_saved_with_text_values_loads_and_is_saved_as_text_again()
        {
            var dir = TempFiles.NewDir("state");
            File.WriteAllText(Path.Combine(dir, "state.json"),
                "{\"pending\":[{\"pid\":1,\"signatureState\":\"Valid\",\"parentSignatureState\":\"Invalid\"},{\"pid\":2,\"signatureState\":\"\"},{\"pid\":3,\"signatureState\":\"7\"}]," +
                "\"networkNotices\":[{\"id\":\"a\",\"signatureState\":\"Unsigned\"}]}");
            var store = new StateStore(dir);
            var state = store.Load();
            Assert.Null(store.LastLoadError);
            Assert.Equal(new SignatureState?[] { SignatureState.Valid, null, null }, state.Pending.Select(p => p.SignatureState));
            Assert.Equal(SignatureState.Invalid, state.Pending[0].ParentSignatureState);
            Assert.Equal(SignatureState.Unsigned, state.NetworkNotices[0].SignatureState);

            store.Save(state);
            var saved = File.ReadAllText(Path.Combine(dir, "state.json"));
            Assert.Contains("\"signatureState\":\"Valid\"", saved);
            Assert.Contains("\"parentSignatureState\":\"Invalid\"", saved);
        }

        [Fact]
        public void An_old_history_line_loads_its_signature()
        {
            var dir = TempFiles.NewDir("hist");
            File.WriteAllText(Path.Combine(dir, "history.jsonl"),
                "{\"timeUtc\":\"2026-12-01T10:00:00.0000000Z\",\"verdict\":\"Freeze\",\"reason\":\"algo\",\"signature\":\"Unsigned\"}\n", new UTF8Encoding(false));
            Assert.Equal(SignatureState.Unsigned, Assert.Single(new History(dir).ReadLastEntries(5)).Signature);
        }

        [Fact]
        public void A_member_view_crosses_the_pipe_as_text()
        {
            var status = new EngineStatus { Frozen = { new FrozenGroupView { Culprit = new MemberView { SignatureState = SignatureState.Valid } } } };
            var bytes = Ipc.Messages.Serialize(new Ipc.PipeResponse { Ok = true, Status = status });
            Assert.Contains("\"signatureState\":\"Valid\"", Encoding.UTF8.GetString(bytes));
            Assert.Equal(SignatureState.Valid, Ipc.Messages.ParseResponse(bytes)!.Status!.Frozen[0].Culprit.SignatureState);
        }
    }
}
