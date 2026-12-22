using Fabx.Core.Localization;
using Xunit;

namespace Fabx.Core.Tests
{
    public class LabelsTests
    {
        [Theory]
        [InlineData("cartera Exodus", "Exodus wallet")]
        [InlineData("cartera MetaMask de Opera GX", "MetaMask wallet in Opera GX")]
        [InlineData("contraseñas de Chrome", "Chrome passwords")]
        [InlineData("clave de contraseñas de Firefox", "Firefox password key")]
        [InlineData("contraseñas.txt del escritorio", "contraseñas.txt on the desktop")]
        [InlineData("algo que alguien añadió a su fabx.json", "algo que alguien añadió a su fabx.json")]
        [InlineData("contraseñas de ", "contraseñas de ")]
        [InlineData("", "")]
        public void A_known_label_is_said_in_English(string label, string english) => Assert.Equal(english, Labels.InEnglish(label));

        [Fact]
        public void A_message_says_its_labels_in_its_language()
        {
            var reason = Reasons.ChildOfProcess.With(12, Reasons.SignedGuarded.With("Acme", "cookies de Edge"));
            Assert.Equal("child of process 12: a signed program (Acme) read Edge cookies; it is not frozen", reason.En);
            Assert.Contains("leyó cookies de Edge", reason.Es);
        }
    }
}
