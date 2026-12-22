using System;

namespace Fabx.Core.Localization
{
    /// <summary>
    /// The labels of the shipped fabx.json ("contraseñas de Chrome", "cartera Exodus") in English. The configuration, the state and the
    /// history keep the Spanish one; a label someone wrote in their own fabx.json is shown as it is.
    /// </summary>
    public static class Labels
    {
        // The rest of the label is the application's name. In order: the first start that fits.
        private static readonly (string Start, string English)[] Forms =
        {
            ("contraseñas de ", "{0} passwords"),
            ("clave de contraseñas de ", "{0} password key"),
            ("clave de cifrado de ", "{0} encryption key"),
            ("cookies de ", "{0} cookies"),
            ("tarjetas y autocompletar de ", "{0} cards and autofill"),
            ("cartera MetaMask de ", "MetaMask wallet in {0}"),
            ("cartera ", "{0} wallet"),
            ("sesión de ", "{0} session"),
            ("cuentas de ", "{0} accounts"),
            ("autorización de ", "{0} authorization"),
            ("servidores guardados de ", "{0} saved servers"),
            ("servidores de ", "{0} servers"),
            ("contraseñas.txt del escritorio", "contraseñas.txt on the desktop"),
            ("archivo de prueba del ladrón falso", "the fake stealer's test file"),
        };

        public static string InEnglish(string label)
        {
            foreach (var (start, english) in Forms)
            {
                if (!label.StartsWith(start, StringComparison.Ordinal)) continue;
                var name = label.Substring(start.Length);
                var needsName = english.Contains("{0}");
                if (needsName ? name.Length > 0 : name.Length == 0) return english.Replace("{0}", name);
            }
            return label;
        }
    }
}
